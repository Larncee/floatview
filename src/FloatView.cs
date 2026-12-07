// FloatView - a borderless, per-pixel-transparent image/GIF viewer for Windows.
// Compiled with the .NET Framework C# compiler (C# 5), see build_windows.bat.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FloatView
{
    static class Program
    {
        public const string ImageFilter =
            "Images (*.gif;*.png;*.jpg;*.jpeg;*.bmp;*.ico;*.tif;*.tiff)|*.gif;*.png;*.jpg;*.jpeg;*.bmp;*.ico;*.tif;*.tiff|All files (*.*)|*.*";

        [STAThread]
        static void Main(string[] args)
        {
            Native.EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string path = args.Length > 0 ? args[0] : null;
            if (path == null)
            {
                using (OpenFileDialog dlg = new OpenFileDialog())
                {
                    dlg.Title = "Open an image or GIF";
                    dlg.Filter = ImageFilter;
                    if (dlg.ShowDialog() != DialogResult.OK) return;
                    path = dlg.FileName;
                }
            }

            Image image;
            try
            {
                image = LoadImage(path);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Couldn't open \"" + path + "\".\n\n" + ex.Message, "FloatView",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            FloatForm form = new FloatForm(image, Path.GetFullPath(path));
            Track(form);
            form.Show();
            Application.Run();
        }

        static int openWindows;

        // Keeps the app running until every window (including Multiply copies) is closed.
        public static void Track(Form form)
        {
            openWindows++;
            form.FormClosed += delegate { if (--openWindows == 0) Application.ExitThread(); };
        }

        public static Image LoadImage(string path)
        {
            // Load from memory so the file isn't locked while it's displayed.
            // The stream must stay alive for the lifetime of the Image.
            MemoryStream stream = new MemoryStream(File.ReadAllBytes(path));
            Image image = Image.FromStream(stream);
            if (!IsAnimated(image)) ApplyExifOrientation(image);
            return image;
        }

        public static bool IsAnimated(Image image)
        {
            return Array.IndexOf(image.FrameDimensionsList, FrameDimension.Time.Guid) >= 0
                && image.GetFrameCount(FrameDimension.Time) > 1;
        }

        static void ApplyExifOrientation(Image image)
        {
            const int OrientationTag = 0x0112;
            if (Array.IndexOf(image.PropertyIdList, OrientationTag) < 0) return;
            switch (image.GetPropertyItem(OrientationTag).Value[0])
            {
                case 2: image.RotateFlip(RotateFlipType.RotateNoneFlipX); break;
                case 3: image.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                case 4: image.RotateFlip(RotateFlipType.Rotate180FlipX); break;
                case 5: image.RotateFlip(RotateFlipType.Rotate90FlipX); break;
                case 6: image.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                case 7: image.RotateFlip(RotateFlipType.Rotate270FlipX); break;
                case 8: image.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
            }
        }
    }

    // Fun effects (Bounce, DVD, Follow me, Peekaboo, Rainbow, Multiply) live in FloatView.Fun.cs.
    partial class FloatForm : Form
    {
        const int GripSize = 14;      // corner resize zones
        const int CornerReveal = 40;  // how close to a corner reveals its resize marker
        const int CornerArm = 18;
        const int CornerInset = 3;
        const int BtnSize = 26;
        const int BtnMargin = 12;
        const int BtnGap = 6;
        const int HotZonePad = 16;    // how far around the buttons hovering reveals them
        const int MinSide = 40;

        enum Hot { None, Close, Pin }

        Image image;
        float aspect;
        int frameCount;
        int[] frameDelays;
        readonly ImageAttributes drawAttrs = new ImageAttributes();
        readonly Timer animTimer = new Timer();
        readonly Timer hoverTimer = new Timer();
        readonly Rectangle initialBounds;
        string path;
        int frame;
        bool showButtons;
        bool pinned;
        byte opacity = 255;
        int userRotation;    // clockwise degrees: 0, 90, 180 or 270
        bool userFlip;       // mirrored (applied before the rotation)
        ToolStripMenuItem pinItem, pauseItem, opacityMenu;
        Hot hot = Hot.None;
        int nearCorner;      // HT* code of the corner the cursor is near, or 0
        bool inCornerGrip;   // cursor is inside that corner's resize zone

        // Off-screen 32bpp premultiplied surface handed to UpdateLayeredWindow.
        IntPtr memDC, hBitmap, oldBitmap;
        Bitmap surface;
        Size surfaceSize;

        public FloatForm(Image image, string path)
        {
            SetImageState(image, path);
            drawAttrs.SetWrapMode(WrapMode.TileFlipXY); // avoids faint edge halos when scaling

            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            ShowInTaskbar = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            float scale = Math.Min(1f, Math.Min(wa.Width * 0.8f / image.Width, wa.Height * 0.8f / image.Height));
            float smaller = Math.Min(image.Width, image.Height) * scale;
            if (smaller < 64) scale *= 64 / smaller; // tiny images get enlarged so the buttons fit
            int w = Math.Max(1, (int)Math.Round(image.Width * scale));
            int h = Math.Max(1, (int)Math.Round(image.Height * scale));
            initialBounds = new Rectangle(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h);
            Bounds = initialBounds;

            animTimer.Tick += delegate { NextFrame(); };
            InitFun();
            hoverTimer.Interval = 100;
            hoverTimer.Tick += delegate
            {
                Point p = PointToClient(Cursor.Position);
                UpdateHover(p, ClientRectangle.Contains(p));
            };
            ContextMenuStrip = BuildMenu();
        }

        void SetImageState(Image newImage, string newPath)
        {
            image = newImage;
            path = newPath;
            Text = Path.GetFileName(path);
            aspect = (float)image.Width / image.Height;
            frameCount = Program.IsAnimated(image) ? image.GetFrameCount(FrameDimension.Time) : 1;
            frameDelays = ReadFrameDelays();
            frame = 0;
        }

        void StartAnimation()
        {
            animTimer.Stop();
            if (frameCount <= 1) return;
            animTimer.Interval = frameDelays[0];
            animTimer.Start();
        }

        int[] ReadFrameDelays()
        {
            int[] delays = new int[frameCount];
            byte[] raw = null;
            try { raw = image.GetPropertyItem(0x5100).Value; } catch (ArgumentException) { }
            for (int i = 0; i < frameCount; i++)
            {
                // Stored in 1/100ths of a second. Like browsers, treat near-zero delays as 100ms.
                int ms = raw != null && raw.Length >= (i + 1) * 4 ? BitConverter.ToInt32(raw, i * 4) * 10 : 100;
                delays[i] = ms < 20 ? 100 : ms;
            }
            return delays;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_LAYERED;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // No open/close zoom animation, so the image appears at its final size immediately.
            int disable = 1;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_TRANSITIONS_FORCEDISABLED, ref disable, sizeof(int));
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // WinForms sizes the window as if it had a title bar and border (shrinking it by
            // their thickness), so set the real bounds directly now that the window exists.
            Native.SetWindowPos(Handle, IntPtr.Zero, initialBounds.X, initialBounds.Y,
                initialBounds.Width, initialBounds.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            Render();
            StartAnimation();
            StartFun();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (isCopy) TuckBehindParent();
            else BringToFront(this);
        }

        // Windows often refuses to let a newly started app take focus (e.g. after the file
        // dialog closes), so borrow the foreground window's input state to come to the front.
        static void BringToFront(Form form)
        {
            IntPtr fg = Native.GetForegroundWindow();
            uint fgThread = Native.GetWindowThreadProcessId(fg, IntPtr.Zero);
            uint myThread = Native.GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != myThread && Native.AttachThreadInput(myThread, fgThread, true);
            bool wasTopMost = form.TopMost;
            form.TopMost = true;               // jump above everything...
            form.TopMost = wasTopMost;         // ...then settle at the top of the normal windows
            Native.BringWindowToTop(form.Handle);
            Native.SetForegroundWindow(form.Handle);
            form.Activate();
            if (attached) Native.AttachThreadInput(myThread, fgThread, false);
        }

        void NextFrame()
        {
            frame = (frame + 1) % frameCount;
            image.SelectActiveFrame(FrameDimension.Time, frame);
            animTimer.Interval = frameDelays[frame];
            Render();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Render();
        }

        // ---- Layout -------------------------------------------------------------

        Rectangle CloseRect
        {
            get { return new Rectangle(ClientSize.Width - BtnMargin - BtnSize, BtnMargin, BtnSize, BtnSize); }
        }

        Rectangle PinRect
        {
            get { Rectangle c = CloseRect; return new Rectangle(c.X - BtnGap - BtnSize, c.Y, BtnSize, BtnSize); }
        }

        Rectangle HotZone
        {
            get { return Rectangle.FromLTRB(PinRect.Left - HotZonePad, 0, ClientSize.Width, CloseRect.Bottom + HotZonePad); }
        }

        int CornerHitTest(Point p)
        {
            bool left = p.X < GripSize, right = p.X >= ClientSize.Width - GripSize;
            bool top = p.Y < GripSize, bottom = p.Y >= ClientSize.Height - GripSize;
            if (top && left) return Native.HTTOPLEFT;
            if (top && right) return Native.HTTOPRIGHT;
            if (bottom && left) return Native.HTBOTTOMLEFT;
            if (bottom && right) return Native.HTBOTTOMRIGHT;
            return 0;
        }

        int NearCorner(Point p)
        {
            int w = ClientSize.Width, h = ClientSize.Height;
            bool left = p.X < w / 2, top = p.Y < h / 2;
            int dx = left ? p.X : w - 1 - p.X;
            int dy = top ? p.Y : h - 1 - p.Y;
            if (dx >= CornerReveal || dy >= CornerReveal) return 0;
            return top ? (left ? Native.HTTOPLEFT : Native.HTTOPRIGHT)
                       : (left ? Native.HTBOTTOMLEFT : Native.HTBOTTOMRIGHT);
        }

        // ---- Mouse --------------------------------------------------------------

        void UpdateHover(Point p, bool inside)
        {
            bool show = inside && HotZone.Contains(p);
            Hot newHot = !show ? Hot.None
                : CloseRect.Contains(p) ? Hot.Close
                : PinRect.Contains(p) ? Hot.Pin
                : Hot.None;
            // Hide the corner marker while a button is hovered so the two don't compete.
            int newCorner = inside && newHot == Hot.None ? NearCorner(p) : 0;
            bool newInGrip = newCorner != 0 && CornerHitTest(p) != 0;
            hoverTimer.Enabled = show || newCorner != 0;
            if (show == showButtons && newHot == hot && newCorner == nearCorner && newInGrip == inCornerGrip) return;
            showButtons = show;
            hot = newHot;
            nearCorner = newCorner;
            inCornerGrip = newInGrip;
            Cursor = hot != Hot.None ? Cursors.Hand : Cursors.Default;
            Render();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            UpdateHover(e.Location, true);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || hot != Hot.None) return;
            // Let Windows drag the whole window as if it were a title bar.
            Native.ReleaseCapture();
            Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)Native.HTCAPTION, IntPtr.Zero);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (hot == Hot.Close && CloseRect.Contains(e.Location))
            {
                Close();
            }
            else if (hot == Hot.Pin && PinRect.Contains(e.Location))
            {
                TogglePin();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) Close();
            else if (e.Control && e.KeyCode == Keys.R) ReplaceImage();
            else if (e.Control && e.KeyCode == Keys.O) OpenMore();
            else if (e.Control && e.KeyCode == Keys.C) CopyImage();
            else if (e.KeyCode == Keys.Space) TogglePause();
        }

        // ---- Context menu -------------------------------------------------------

        ContextMenuStrip BuildMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add(MenuItem("Replace image...", "Ctrl+R", delegate { ReplaceImage(); }));
            menu.Items.Add(MenuItem("Open new image...", "Ctrl+O", delegate { OpenMore(); }));
            menu.Items.Add(MenuItem("Show in folder", null, delegate { ShowInFolder(); }));
            menu.Items.Add(new ToolStripSeparator());

            pinItem = MenuItem("Pin on top", null, delegate { TogglePin(); });
            menu.Items.Add(pinItem);

            ToolStripMenuItem sizeMenu = new ToolStripMenuItem("Size");
            foreach (int percent in new[] { 25, 50, 100, 200, 300 })
            {
                float scale = percent / 100f;
                string label = percent == 100 ? "100% (actual size)" : percent + "%";
                sizeMenu.DropDownItems.Add(MenuItem(label, null, delegate
                {
                    SizeF s = OrientedSize(scale);
                    ResizeAroundCenter(s.Width, s.Height);
                }));
            }
            sizeMenu.DropDownItems.Add(new ToolStripSeparator());
            sizeMenu.DropDownItems.Add(MenuItem("Fit to screen", null, delegate { FitToScreen(); }));
            menu.Items.Add(sizeMenu);

            ToolStripMenuItem rotateMenu = new ToolStripMenuItem("Rotate");
            rotateMenu.DropDownItems.Add(MenuItem("Rotate right", null, delegate { Rotate(90); }));
            rotateMenu.DropDownItems.Add(MenuItem("Rotate left", null, delegate { Rotate(-90); }));
            rotateMenu.DropDownItems.Add(MenuItem("Rotate 180°", null, delegate { Rotate(180); }));
            rotateMenu.DropDownItems.Add(new ToolStripSeparator());
            rotateMenu.DropDownItems.Add(MenuItem("Flip horizontal", null, delegate { Flip(false); }));
            rotateMenu.DropDownItems.Add(MenuItem("Flip vertical", null, delegate { Flip(true); }));
            rotateMenu.DropDownItems.Add(new ToolStripSeparator());
            rotateMenu.DropDownItems.Add(MenuItem("Reset", null, delegate { ResetOrientation(); }));
            menu.Items.Add(rotateMenu);

            opacityMenu = new ToolStripMenuItem("Opacity");
            foreach (int percent in new[] { 100, 90, 80, 70, 60, 50, 40, 30, 20, 10 })
            {
                byte alpha = (byte)Math.Round(percent * 2.55);
                ToolStripMenuItem item = MenuItem(percent + "%", null, delegate { opacity = alpha; Render(); });
                item.Tag = alpha;
                opacityMenu.DropDownItems.Add(item);
            }
            menu.Items.Add(opacityMenu);

            pauseItem = MenuItem("Pause animation", "Space", delegate { TogglePause(); });
            menu.Items.Add(pauseItem);

            menu.Items.Add(BuildFunMenu());

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(MenuItem("Copy image", "Ctrl+C", delegate { CopyImage(); }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(MenuItem("Close", "Esc", delegate { Close(); }));

            menu.Opening += delegate
            {
                pinItem.Checked = pinned;
                UpdateFunMenu();
                pauseItem.Visible = frameCount > 1; // the image may have been replaced since
                pauseItem.Text = animTimer.Enabled ? "Pause animation" : "Play animation";
                foreach (ToolStripMenuItem item in opacityMenu.DropDownItems)
                    item.Checked = (byte)item.Tag == opacity;
            };
            return menu;
        }

        static ToolStripMenuItem MenuItem(string text, string shortcut, EventHandler onClick)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text, null, onClick);
            if (shortcut != null) item.ShortcutKeyDisplayString = shortcut;
            return item;
        }

        string[] ChooseImages(string title, bool multiple)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = title;
                dlg.Filter = Program.ImageFilter;
                dlg.Multiselect = multiple;
                dlg.InitialDirectory = Path.GetDirectoryName(path);
                return dlg.ShowDialog(this) == DialogResult.OK ? dlg.FileNames : new string[0];
            }
        }

        void OpenMore()
        {
            foreach (string file in ChooseImages("Open image(s) in new windows", true))
                Process.Start(Application.ExecutablePath, "\"" + file + "\"");
        }

        void ReplaceImage()
        {
            string[] files = ChooseImages("Replace image", false);
            if (files.Length == 0) return;

            Image newImage;
            try
            {
                newImage = Program.LoadImage(files[0]);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Couldn't open \"" + files[0] + "\".\n\n" + ex.Message, "FloatView",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            animTimer.Stop();
            Image oldImage = image;
            SetImageState(newImage, Path.GetFullPath(files[0]));
            oldImage.Dispose();
            userRotation = 0; // a new image starts the right way up
            userFlip = false;

            // Keep the window's position and roughly its on-screen area, reshaped to the new image.
            Rectangle b = RestBounds;
            float h = (float)Math.Sqrt((double)b.Width * b.Height / aspect);
            ResizeAroundCenter(h * aspect, h);
            Render(); // the size may not have changed, so OnResize might not fire
            StartAnimation();
        }

        void ShowInFolder()
        {
            Process.Start("explorer.exe", "/select,\"" + path + "\"");
        }

        void TogglePin()
        {
            pinned = !pinned;
            TopMost = pinned;
            Render();
        }

        void TogglePause()
        {
            if (frameCount > 1) animTimer.Enabled = !animTimer.Enabled;
        }

        void ResizeAroundCenter(float w, float h)
        {
            float smaller = Math.Min(w, h);
            if (smaller < MinSide) { w *= MinSide / smaller; h *= MinSide / smaller; }
            Rectangle b = RestBounds;
            int iw = (int)Math.Round(w), ih = (int)Math.Round(h);
            int cx = b.X + b.Width / 2, cy = b.Y + b.Height / 2;
            SetRestBounds(cx - iw / 2, cy - ih / 2, iw, ih);
        }

        void FitToScreen()
        {
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            SizeF natural = OrientedSize(1);
            SizeF s = OrientedSize(Math.Min(wa.Width * 0.9f / natural.Width, wa.Height * 0.9f / natural.Height));
            int w = (int)Math.Round(s.Width), h = (int)Math.Round(s.Height);
            SetRestBounds(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h);
        }

        // ---- Orientation --------------------------------------------------------

        int TotalRotation
        {
            get { return (userRotation + peekRotation) % 360; }
        }

        // Width / height of the window as currently shown (including any Peekaboo turn).
        float DisplayAspect
        {
            get { return TotalRotation % 180 == 0 ? aspect : 1 / aspect; }
        }

        // The image's size at `scale` with the user's rotation applied.
        SizeF OrientedSize(float scale)
        {
            return userRotation % 180 == 0
                ? new SizeF(image.Width * scale, image.Height * scale)
                : new SizeF(image.Height * scale, image.Width * scale);
        }

        void Rotate(int clockwiseDegrees)
        {
            userRotation = ((userRotation + clockwiseDegrees) % 360 + 360) % 360;
            OrientationChanged(clockwiseDegrees % 180 != 0);
        }

        void Flip(bool vertical)
        {
            // Flips are in screen space, but stored as an image-space flip followed by the
            // rotation, so fold the current rotation into the new state.
            userRotation = ((vertical ? 180 - userRotation : -userRotation) % 360 + 360) % 360;
            userFlip = !userFlip;
            OrientationChanged(false);
        }

        void ResetOrientation()
        {
            bool swap = userRotation % 180 != 0;
            userRotation = 0;
            userFlip = false;
            OrientationChanged(swap);
        }

        void OrientationChanged(bool swapSides)
        {
            if (swapSides)
            {
                Rectangle b = RestBounds;
                int cx = b.X + b.Width / 2, cy = b.Y + b.Height / 2;
                SetRestBounds(cx - b.Height / 2, cy - b.Width / 2, b.Height, b.Width);
            }
            Render(); // the size may not have changed, so OnResize might not fire
        }

        void CopyImage()
        {
            // Copies the current frame. The PNG format keeps transparency for apps that support it.
            try
            {
                using (Bitmap copy = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb))
                using (MemoryStream png = new MemoryStream())
                {
                    using (Graphics g = Graphics.FromImage(copy))
                        g.DrawImage(image, 0, 0, image.Width, image.Height);
                    // Match the on-screen orientation. GDI+ rotates then flips, which equals our
                    // flip-then-rotate when the rotation is reversed.
                    int rotation = userFlip ? (360 - userRotation) % 360 : userRotation;
                    copy.RotateFlip((RotateFlipType)((userFlip ? 4 : 0) + rotation / 90));
                    copy.Save(png, ImageFormat.Png);
                    DataObject data = new DataObject();
                    data.SetImage(copy);
                    data.SetData("PNG", false, png);
                    Clipboard.SetDataObject(data, true);
                }
            }
            catch (ExternalException)
            {
                MessageBox.Show(this, "The clipboard is busy, please try again.", "FloatView");
            }
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case Native.WM_NCHITTEST:
                {
                    long lp = m.LParam.ToInt64();
                    Point p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                    int corner = CornerHitTest(p);
                    m.Result = (IntPtr)(corner != 0 ? corner : Native.HTCLIENT);
                    return;
                }
                case Native.WM_NCMOUSEMOVE:
                {
                    // Corner zones are non-client, so they don't raise OnMouseMove.
                    Point p = PointToClient(Cursor.Position);
                    UpdateHover(p, ClientRectangle.Contains(p));
                    break;
                }
                case Native.WM_SIZING:
                    KeepAspectRatio(m.WParam.ToInt32(), m.LParam);
                    m.Result = (IntPtr)1;
                    return;
                case Native.WM_GETMINMAXINFO:
                    base.WndProc(ref m);
                    Marshal.WriteInt32(m.LParam, 24, 1); // ptMinTrackSize.x
                    Marshal.WriteInt32(m.LParam, 28, 1); // ptMinTrackSize.y
                    Marshal.WriteInt32(m.LParam, 32, 16384); // ptMaxTrackSize.x (allow larger than the screen)
                    Marshal.WriteInt32(m.LParam, 36, 16384); // ptMaxTrackSize.y
                    return;
                case Native.WM_ENTERSIZEMOVE:
                    OnMoveSizeStart();
                    break;
                case Native.WM_EXITSIZEMOVE:
                    OnMoveSizeEnd();
                    break;
                case Native.WM_DPICHANGED:
                    // Keep the image at its current pixel size when moving between monitors.
                    m.Result = IntPtr.Zero;
                    return;
            }
            base.WndProc(ref m);
        }

        void KeepAspectRatio(int edge, IntPtr rectPtr)
        {
            Native.RECT r = (Native.RECT)Marshal.PtrToStructure(rectPtr, typeof(Native.RECT));
            float w = r.Right - r.Left, h = r.Bottom - r.Top;
            float aspect = DisplayAspect;

            // Grow whichever dimension is lagging so the drag always follows the larger movement.
            if (w / Math.Max(1f, h) > aspect) h = w / aspect;
            else w = h * aspect;
            float smaller = Math.Min(w, h);
            if (smaller < MinSide) { w *= MinSide / smaller; h *= MinSide / smaller; }

            int iw = (int)Math.Round(w), ih = (int)Math.Round(h);
            if (edge == Native.WMSZ_LEFT || edge == Native.WMSZ_TOPLEFT || edge == Native.WMSZ_BOTTOMLEFT)
                r.Left = r.Right - iw;
            else
                r.Right = r.Left + iw;
            if (edge == Native.WMSZ_TOP || edge == Native.WMSZ_TOPLEFT || edge == Native.WMSZ_TOPRIGHT)
                r.Top = r.Bottom - ih;
            else
                r.Bottom = r.Top + ih;
            Marshal.StructureToPtr(r, rectPtr, false);
        }

        // ---- Rendering ----------------------------------------------------------

        void Render()
        {
            if (!IsHandleCreated) return;
            int w = Math.Max(1, ClientSize.Width), h = Math.Max(1, ClientSize.Height);
            EnsureSurface(w, h);

            using (Graphics g = Graphics.FromImage(surface))
            {
                // Near-zero alpha is invisible but keeps fully transparent pixels clickable,
                // so the whole window can be dragged and its corners resized. It's raised at
                // lower opacities so it still ends up at least 1 after the window fade.
                g.Clear(Color.FromArgb((255 + opacity - 1) / opacity, 0, 0, 0));
                ApplyColorEffect();
                int squashPx = (int)Math.Round(h * bounceSquash); // flattens toward the bottom edge
                DrawOriented(g, new Rectangle(0, squashPx, w, h - squashPx));
                if (nearCorner != 0) DrawCornerMarker(g, w, h);
                if (showButtons) DrawButtons(g);
            }

            Native.SIZE size = new Native.SIZE { cx = w, cy = h };
            Native.POINT src = new Native.POINT();
            Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION
            {
                BlendOp = Native.AC_SRC_OVER,
                SourceConstantAlpha = opacity,
                AlphaFormat = Native.AC_SRC_ALPHA
            };
            IntPtr screenDC = Native.GetDC(IntPtr.Zero);
            Native.UpdateLayeredWindow(Handle, screenDC, IntPtr.Zero, ref size, memDC, ref src, 0, ref blend, Native.ULW_ALPHA);
            Native.ReleaseDC(IntPtr.Zero, screenDC);
        }

        // Draws the image filling `target`, rotated/flipped by the user's orientation plus any
        // Peekaboo turn. Flip is applied in image space first, then the rotation.
        void DrawOriented(Graphics g, Rectangle target)
        {
            int rotation = TotalRotation;
            bool sideways = rotation % 180 != 0;
            float iw = sideways ? target.Height : target.Width;
            float ih = sideways ? target.Width : target.Height;
            bool pixelArtZoom = iw >= image.Width * 2 && ih >= image.Height * 2;
            g.InterpolationMode = pixelArtZoom ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            GraphicsState state = g.Save();
            g.TranslateTransform(target.X + target.Width / 2f, target.Y + target.Height / 2f);
            g.RotateTransform(rotation);
            if (userFlip) g.ScaleTransform(-1, 1);
            PointF[] corners = { new PointF(-iw / 2, -ih / 2), new PointF(iw / 2, -ih / 2), new PointF(-iw / 2, ih / 2) };
            g.DrawImage(image, corners, new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, drawAttrs);
            g.Restore(state);
        }

        void EnsureSurface(int w, int h)
        {
            if (surface != null && surfaceSize.Width == w && surfaceSize.Height == h) return;
            FreeSurface();
            if (memDC == IntPtr.Zero) memDC = Native.CreateCompatibleDC(IntPtr.Zero);

            Native.BITMAPINFOHEADER bi = new Native.BITMAPINFOHEADER();
            bi.biSize = Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER));
            bi.biWidth = w;
            bi.biHeight = -h; // top-down
            bi.biPlanes = 1;
            bi.biBitCount = 32;
            IntPtr bits;
            hBitmap = Native.CreateDIBSection(memDC, ref bi, 0, out bits, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero) throw new OutOfMemoryException("Couldn't allocate a " + w + "x" + h + " surface.");
            oldBitmap = Native.SelectObject(memDC, hBitmap);
            surface = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, bits);
            surfaceSize = new Size(w, h);
        }

        void FreeSurface()
        {
            if (surface == null) return;
            surface.Dispose();
            surface = null;
            Native.SelectObject(memDC, oldBitmap);
            Native.DeleteObject(hBitmap);
            hBitmap = IntPtr.Zero;
        }

        void DrawCornerMarker(Graphics g, int w, int h)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool left = nearCorner == Native.HTTOPLEFT || nearCorner == Native.HTBOTTOMLEFT;
            bool top = nearCorner == Native.HTTOPLEFT || nearCorner == Native.HTTOPRIGHT;
            float cx = left ? CornerInset : w - 1 - CornerInset;
            float cy = top ? CornerInset : h - 1 - CornerInset;
            float sx = left ? CornerArm : -CornerArm, sy = top ? CornerArm : -CornerArm;
            PointF[] bracket = { new PointF(cx + sx, cy), new PointF(cx, cy), new PointF(cx, cy + sy) };

            // Dark outline under a white stroke so it reads on light and dark images alike.
            using (Pen shadow = new Pen(Color.FromArgb(inCornerGrip ? 170 : 120, 0, 0, 0), 5.5f))
            using (Pen stroke = new Pen(Color.FromArgb(inCornerGrip ? 255 : 190, 255, 255, 255), 3f))
            {
                shadow.StartCap = shadow.EndCap = stroke.StartCap = stroke.EndCap = LineCap.Round;
                shadow.LineJoin = stroke.LineJoin = LineJoin.Round;
                g.DrawLines(shadow, bracket);
                g.DrawLines(stroke, bracket);
            }
        }

        void DrawButtons(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color pinBack = pinned
                ? Color.FromArgb(hot == Hot.Pin ? 255 : 230, 0, 120, 215)
                : Color.FromArgb(hot == Hot.Pin ? 235 : 170, 32, 32, 32);
            DrawCircle(g, PinRect, pinBack);
            DrawPinGlyph(g, PinRect, pinned);

            Color closeBack = hot == Hot.Close ? Color.FromArgb(245, 232, 17, 35) : Color.FromArgb(170, 32, 32, 32);
            DrawCircle(g, CloseRect, closeBack);
            DrawCloseGlyph(g, CloseRect);
        }

        static void DrawCircle(Graphics g, Rectangle r, Color fill)
        {
            using (SolidBrush b = new SolidBrush(fill))
                g.FillEllipse(b, r);
            using (Pen outline = new Pen(Color.FromArgb(90, 255, 255, 255), 1f))
                g.DrawEllipse(outline, r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f);
        }

        static void DrawCloseGlyph(Graphics g, Rectangle r)
        {
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, d = 5f;
            using (Pen p = new Pen(Color.White, 2f))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                g.DrawLine(p, cx - d, cy - d, cx + d, cy + d);
                g.DrawLine(p, cx + d, cy - d, cx - d, cy + d);
            }
        }

        static void DrawPinGlyph(Graphics g, Rectangle r, bool pinned)
        {
            GraphicsState state = g.Save();
            g.TranslateTransform(r.X + r.Width / 2f, r.Y + r.Height / 2f);
            if (!pinned) g.RotateTransform(45); // tilted when loose, upright when pinned
            using (SolidBrush b = new SolidBrush(Color.White))
            using (Pen needle = new Pen(Color.White, 1.6f))
            {
                needle.StartCap = needle.EndCap = LineCap.Round;
                g.FillRectangle(b, -4f, -8f, 8f, 2.2f);     // cap
                g.FillRectangle(b, -2.4f, -6f, 4.8f, 5.5f); // body
                g.FillRectangle(b, -5.5f, -1f, 11f, 2.2f);  // collar
                g.DrawLine(needle, 0f, 1.5f, 0f, 8f);       // needle
            }
            g.Restore(state);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                animTimer.Dispose();
                fxTimer.Dispose();
                hoverTimer.Dispose();
                drawAttrs.Dispose();
                image.Dispose();
            }
            FreeSurface();
            if (memDC != IntPtr.Zero) { Native.DeleteDC(memDC); memDC = IntPtr.Zero; }
            base.Dispose(disposing);
        }
    }

    static class Native
    {
        public const int WS_EX_LAYERED = 0x80000;
        public const int WM_NCHITTEST = 0x0084;
        public const int WM_NCMOUSEMOVE = 0x00A0;
        public const int WM_NCLBUTTONDOWN = 0x00A1;
        public const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
        public const int WM_SIZING = 0x0214;
        public const int WM_GETMINMAXINFO = 0x0024;
        public const int WM_DPICHANGED = 0x02E0;
        public const int HTCLIENT = 1;
        public const int HTCAPTION = 2;
        public const int HTTOPLEFT = 13;
        public const int HTTOPRIGHT = 14;
        public const int HTBOTTOMLEFT = 16;
        public const int HTBOTTOMRIGHT = 17;
        public const int WMSZ_LEFT = 1;
        public const int WMSZ_TOP = 3;
        public const int WMSZ_TOPLEFT = 4;
        public const int WMSZ_TOPRIGHT = 5;
        public const int WMSZ_BOTTOMLEFT = 7;
        public const int ULW_ALPHA = 2;
        public const byte AC_SRC_OVER = 0;
        public const byte AC_SRC_ALPHA = 1;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int x, y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION
        {
            public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const int WM_ENTERSIZEMOVE = 0x0231;
        public const int WM_EXITSIZEMOVE = 0x0232;

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage,
            out IntPtr bits, IntPtr section, uint offset);

        public static void EnableDpiAwareness()
        {
            // Per-monitor v2 so images show at true pixel size; fall back on older Windows.
            try { if (SetProcessDpiAwarenessContext((IntPtr)(-4))) return; }
            catch (EntryPointNotFoundException) { }
            try { SetProcessDPIAware(); } catch (EntryPointNotFoundException) { }
        }
    }
}

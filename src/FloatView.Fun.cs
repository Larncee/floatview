// FloatView fun effects: Bounce, DVD screensaver, Follow me, Peekaboo, Rainbow and Multiply.
// The motion effects all move the window, so only one runs at a time; Rainbow only changes
// colours and combines with any of them. Everything is driven by one shared timer (fxTimer).
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace FloatView
{
    partial class FloatForm
    {
        enum Motion { None, Bounce, Dvd, Follow, Peekaboo }
        enum PeekPhase { Moving, Hidden, Peeking }

        const double BouncePeriod = 0.45;  // seconds per hop
        const double DvdSpeed = 220;       // pixels per second on each axis
        const int PeekSliver = 6;          // pixels left on screen while hiding, so it can still be grabbed
        const double SpawnDuration = 0.9;  // seconds for a Multiply copy to pop out and settle
        const int MultiplyCount = 5;

        static readonly Random rng = new Random();
        readonly Timer fxTimer = new Timer();
        readonly Stopwatch fxClock = Stopwatch.StartNew();
        double lastFxTime;
        bool fxDirty;                      // a tick changed something Render() draws

        ToolStripMenuItem bounceItem, dvdItem, followItem, peekItem, colourMenu;

        // Colour overlays, shared by the Colour menu and the DVD screensaver.
        static readonly string[] ColourNames = { "Red", "Orange", "Yellow", "Green", "Cyan", "Blue", "Purple", "Pink" };
        static readonly float[] ColourHues = { 0, 30, 55, 120, 180, 220, 275, 320 };
        const float ColourTint = 0.6f;
        const int NoColour = -1, RainbowColour = -2;

        Motion motion = Motion.None;
        bool motionPaused;                 // while the user drags or resizes
        double motionStart;

        // Bounce
        int bounceRestY;
        float bounceSquash;                // 0..1, how much the image is squashed on landing

        // DVD screensaver
        Rectangle dvdArea;
        double dvdX, dvdY, dvdVX, dvdVY;
        double dvdLastHitX = -10, dvdLastHitY = -20;
        int dvdColour = NoColour;          // index into ColourHues once it has bounced
        double celebrateUntil;

        // Follow me
        double followX, followY;

        // Peekaboo
        Rectangle peekHome, peekArea;
        int peekEdge;                      // 0 left, 1 top, 2 right, 3 bottom
        int peekRotation;                  // extra turn so the image's top faces into the screen
        static readonly int[] PeekEdgeRotation = { 90, 180, 270, 0 };
        PeekPhase peekPhase, phaseAfterTween;
        Point tweenFrom, tweenTo;
        double phaseStart, phaseLength, waitAfterTween;

        // Colour overlay (NoColour, RainbowColour or a ColourHues index), and what Render() draws with
        int colour = NoColour;
        float renderHue, renderTint;
        bool renderRotatesHues;

        // Multiply: copies pop out of their parent's centre and hop to a stop around it
        readonly bool isCopy;
        readonly FloatForm spawnParent;
        bool spawning;
        PointF spawnFrom, spawnTo;
        Size spawnSize;
        double spawnStart;

        double Now { get { return fxClock.Elapsed.TotalSeconds; } }

        FloatForm(Image image, string path, FloatForm parent, PointF target) : this(image, path)
        {
            isCopy = true;
            spawning = true;
            spawnParent = parent;
            Rectangle pb = parent.RestBounds;
            spawnSize = pb.Size;
            spawnFrom = new PointF(pb.X + pb.Width / 2f, pb.Y + pb.Height / 2f);
            spawnTo = target;
            initialBounds = SpawnBounds(0);
            Bounds = initialBounds;

            pinned = parent.pinned;
            TopMost = pinned;
            opacity = parent.opacity;
            colour = parent.colour;
            userRotation = parent.userRotation;
            userFlip = parent.userFlip;
        }

        // Copies appear without stealing focus from the window they came from.
        protected override bool ShowWithoutActivation
        {
            get { return isCopy; }
        }

        void InitFun()
        {
            fxTimer.Interval = 15;
            fxTimer.Tick += delegate { FxTick(); };
        }

        void StartFun()
        {
            spawnStart = lastFxTime = Now;
            UpdateFxTimer();
        }

        void TuckBehindParent()
        {
            if (spawnParent != null && !spawnParent.IsDisposed)
                Native.SetWindowPos(Handle, spawnParent.Handle, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        // ---- Menu ---------------------------------------------------------------

        ToolStripMenuItem BuildFunMenu()
        {
            ToolStripMenuItem fun = new ToolStripMenuItem("Fun");
            bounceItem = MenuItem("Bounce", null, delegate { SetMotion(Motion.Bounce); });
            dvdItem = MenuItem("DVD screensaver", null, delegate { SetMotion(Motion.Dvd); });
            followItem = MenuItem("Follow me", null, delegate { SetMotion(Motion.Follow); });
            peekItem = MenuItem("Peekaboo", null, delegate { SetMotion(Motion.Peekaboo); });

            colourMenu = new ToolStripMenuItem("Colour");
            colourMenu.DropDownItems.Add(ColourItem("None", NoColour));
            colourMenu.DropDownItems.Add(ColourItem("Rainbow", RainbowColour));
            colourMenu.DropDownItems.Add(new ToolStripSeparator());
            for (int i = 0; i < ColourNames.Length; i++)
                colourMenu.DropDownItems.Add(ColourItem(ColourNames[i], i));

            fun.DropDownItems.AddRange(new ToolStripItem[]
            {
                bounceItem, dvdItem, followItem, peekItem,
                new ToolStripSeparator(),
                colourMenu,
                new ToolStripSeparator(),
                MenuItem("Multiply", null, delegate { Multiply(); })
            });
            return fun;
        }

        ToolStripMenuItem ColourItem(string name, int value)
        {
            ToolStripMenuItem item = MenuItem(name, null, delegate { SetColour(value); });
            item.Tag = value;
            return item;
        }

        void UpdateFunMenu()
        {
            bounceItem.Checked = motion == Motion.Bounce;
            dvdItem.Checked = motion == Motion.Dvd;
            followItem.Checked = motion == Motion.Follow;
            peekItem.Checked = motion == Motion.Peekaboo;
            foreach (ToolStripItem item in colourMenu.DropDownItems)
            {
                ToolStripMenuItem menuItem = item as ToolStripMenuItem;
                if (menuItem != null) menuItem.Checked = (int)menuItem.Tag == colour;
            }
        }

        // ---- Motion control -----------------------------------------------------

        void SetMotion(Motion m)
        {
            Motion next = motion == m ? Motion.None : m; // picking the active one turns it off
            StopMotion();
            motion = next;
            if (motion != Motion.None) StartMotion(false);
            UpdateFxTimer();
        }

        void StopMotion()
        {
            switch (motion)
            {
                case Motion.Bounce:
                    MoveTo(Left, bounceRestY);
                    bounceSquash = 0;
                    break;
                case Motion.Dvd:
                    dvdColour = NoColour;
                    celebrateUntil = 0;
                    break;
                case Motion.Peekaboo:
                    // Come back out of hiding, the right way up.
                    peekRotation = 0;
                    Native.SetWindowPos(Handle, IntPtr.Zero, peekHome.X, peekHome.Y, peekHome.Width, peekHome.Height,
                        Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                    break;
            }
            motion = Motion.None;
            motionPaused = false;
            UpdateColorState();
            Render();
        }

        // Anchors the current motion at the window's present position. resume keeps the DVD
        // direction, e.g. after the user drops the window somewhere new.
        void StartMotion(bool resume)
        {
            motionStart = Now;
            motionPaused = false;
            switch (motion)
            {
                case Motion.Bounce:
                    bounceRestY = Top;
                    break;
                case Motion.Dvd:
                    dvdArea = Screen.FromControl(this).WorkingArea;
                    dvdX = Clamp(Left, dvdArea.Left, dvdArea.Right - Width);
                    dvdY = Clamp(Top, dvdArea.Top, dvdArea.Bottom - Height);
                    if (!resume)
                    {
                        dvdVX = rng.Next(2) == 0 ? -DvdSpeed : DvdSpeed;
                        dvdVY = rng.Next(2) == 0 ? -DvdSpeed : DvdSpeed;
                    }
                    break;
                case Motion.Follow:
                    followX = Left;
                    followY = Top;
                    break;
                case Motion.Peekaboo:
                    // Home is stored the right way up; undo any current Peekaboo turn.
                    Rectangle b = Bounds;
                    if (peekRotation % 180 != 0)
                        b = new Rectangle(b.X + (b.Width - b.Height) / 2, b.Y + (b.Height - b.Width) / 2, b.Height, b.Width);
                    peekRotation = 0;
                    peekHome = b;
                    BeginPeekaboo();
                    break;
            }
        }

        // Where the window "lives" when an effect isn't displacing it.
        Rectangle RestBounds
        {
            get
            {
                Rectangle b = Bounds;
                if (motion == Motion.Bounce) b.Y = bounceRestY;
                else if (motion == Motion.Peekaboo) b = peekHome;
                return b;
            }
        }

        void SetRestBounds(int x, int y, int w, int h)
        {
            if (motion == Motion.Peekaboo) peekRotation = 0; // rest bounds are the right way up
            Native.SetWindowPos(Handle, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            if (motion != Motion.None) StartMotion(true); // re-anchor the effect at the new spot
        }

        void OnMoveSizeStart()
        {
            // Hold still while the user drags or resizes.
            motionPaused = true;
            spawning = false;
            if (bounceSquash != 0)
            {
                bounceSquash = 0;
                Render();
            }
        }

        void OnMoveSizeEnd()
        {
            // Carry on from wherever it was dropped.
            if (motion != Motion.None) StartMotion(true);
            UpdateFxTimer();
        }

        void UpdateFxTimer()
        {
            fxTimer.Enabled = motion != Motion.None || rainbow || spawning;
        }

        void FxTick()
        {
            double now = Now;
            double dt = Math.Min(0.05, now - lastFxTime);
            lastFxTime = now;

            if (spawning) SpawnTick(now);
            else if (!motionPaused)
            {
                switch (motion)
                {
                    case Motion.Bounce: BounceTick(now); break;
                    case Motion.Dvd: DvdTick(now, dt); break;
                    case Motion.Follow: FollowTick(dt); break;
                    case Motion.Peekaboo: PeekabooTick(now); break;
                }
            }

            if (UpdateColorState() | fxDirty)
            {
                fxDirty = false;
                Render();
            }
        }

        void MoveTo(int x, int y)
        {
            Native.SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }

        // ---- Bounce -------------------------------------------------------------

        void BounceTick(double now)
        {
            // A ball-style hop: |sin| keeps it on the "ground" briefly between jumps.
            double hop = Math.Abs(Math.Sin(Math.PI * (now - motionStart) / BouncePeriod));
            int height = Math.Max(20, Math.Min(160, (int)(Height * 0.35)));
            MoveTo(Left, bounceRestY - (int)Math.Round(hop * height));

            // Squash the image a little as it touches down.
            float squash = hop < 0.15 ? (float)(1 - hop / 0.15) * 0.12f : 0f;
            if (squash != bounceSquash)
            {
                bounceSquash = squash;
                fxDirty = true;
            }
        }

        // ---- DVD screensaver ----------------------------------------------------

        void DvdTick(double now, double dt)
        {
            dvdX += dvdVX * dt;
            dvdY += dvdVY * dt;
            bool hitX = false, hitY = false;
            if (dvdX <= dvdArea.Left) { dvdX = dvdArea.Left; dvdVX = Math.Abs(dvdVX); hitX = true; }
            else if (dvdX + Width >= dvdArea.Right) { dvdX = dvdArea.Right - Width; dvdVX = -Math.Abs(dvdVX); hitX = true; }
            if (dvdY <= dvdArea.Top) { dvdY = dvdArea.Top; dvdVY = Math.Abs(dvdVY); hitY = true; }
            else if (dvdY + Height >= dvdArea.Bottom) { dvdY = dvdArea.Bottom - Height; dvdVY = -Math.Abs(dvdVY); hitY = true; }

            if (hitX) dvdLastHitX = now;
            if (hitY) dvdLastHitY = now;
            if (hitX || hitY)
            {
                // Like the real thing: a new colour on every bounce...
                int next;
                do next = rng.Next(ColourHues.Length); while (next == dvdColour);
                dvdColour = next;
                // ...and a party when it lands exactly in a corner.
                if (Math.Abs(dvdLastHitX - dvdLastHitY) < 0.12) celebrateUntil = now + 1.5;
            }
            MoveTo((int)Math.Round(dvdX), (int)Math.Round(dvdY));
        }

        // ---- Follow me ----------------------------------------------------------

        void FollowTick(double dt)
        {
            Point cursor = Cursor.Position;
            double w = Width, h = Height;
            double cx = followX + w / 2, cy = followY + h / 2;
            double dx = cursor.X - cx, dy = cursor.Y - cy;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double keep = Math.Max(w, h) / 2 + 50; // stay a little way from the cursor
            if (dist <= keep) return;

            // Ease towards a spot `keep` pixels short of the cursor, like a lazy pet.
            double tx = cursor.X - dx / dist * keep, ty = cursor.Y - dy / dist * keep;
            double k = 1 - Math.Exp(-dt * 4);
            followX += (tx - cx) * k;
            followY += (ty - cy) * k;
            MoveTo((int)Math.Round(followX), (int)Math.Round(followY));
        }

        // ---- Peekaboo -----------------------------------------------------------

        void BeginPeekaboo()
        {
            Screen screen = Screen.FromRectangle(peekHome);
            peekArea = screen.WorkingArea;
            Point c = new Point(peekHome.X + peekHome.Width / 2, peekHome.Y + peekHome.Height / 2);
            int[] dist = { c.X - peekArea.Left, c.Y - peekArea.Top, peekArea.Right - c.X, peekArea.Bottom - c.Y };

            // Hide behind the nearest edge, preferring ones with no other monitor beyond them so
            // the window doesn't "hide" by popping up on the neighbouring screen.
            peekEdge = -1;
            for (int pass = 0; pass < 2 && peekEdge < 0; pass++)
                for (int i = 0; i < 4; i++)
                    if ((pass == 1 || EdgeIsFree(i, screen)) && (peekEdge < 0 || dist[i] < dist[peekEdge]))
                        peekEdge = i;

            // Turn so the top of the image points into the screen (swapping sides for left/right).
            peekRotation = PeekEdgeRotation[peekEdge];
            Size s = peekRotation % 180 == 0 ? peekHome.Size : new Size(peekHome.Height, peekHome.Width);
            Native.SetWindowPos(Handle, IntPtr.Zero, c.X - s.Width / 2, c.Y - s.Height / 2, s.Width, s.Height,
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            Render(); // the size may not have changed, so OnResize might not fire

            PeekTween(PeekPosition(PeekSliver), 0.5, PeekPhase.Hidden, RandomBetween(1.5, 3.5));
        }

        static bool EdgeIsFree(int edge, Screen screen)
        {
            Rectangle b = screen.Bounds;
            Rectangle strip = edge == 0 ? new Rectangle(b.Left - 1, b.Top, 1, b.Height)
                : edge == 1 ? new Rectangle(b.Left, b.Top - 1, b.Width, 1)
                : edge == 2 ? new Rectangle(b.Right, b.Top, 1, b.Height)
                : new Rectangle(b.Left, b.Bottom, b.Width, 1);
            foreach (Screen other in Screen.AllScreens)
                if (!other.Equals(screen) && other.Bounds.IntersectsWith(strip)) return false;
            return true;
        }

        // Window position with `shown` pixels poking out from behind the chosen edge.
        Point PeekPosition(int shown)
        {
            int w = Width, h = Height;
            Rectangle a = peekArea;
            bool sideways = peekEdge == 0 || peekEdge == 2;
            int homeX = peekHome.X + peekHome.Width / 2 - w / 2, homeY = peekHome.Y + peekHome.Height / 2 - h / 2;
            int along = sideways ? (int)Clamp(homeY, a.Top, a.Bottom - h) : (int)Clamp(homeX, a.Left, a.Right - w);
            switch (peekEdge)
            {
                case 0: return new Point(a.Left - w + shown, along);
                case 1: return new Point(along, a.Top - h + shown);
                case 2: return new Point(a.Right - shown, along);
                default: return new Point(along, a.Bottom - shown);
            }
        }

        int PeekAmount
        {
            get { return Math.Max(24, (int)((peekEdge == 0 || peekEdge == 2 ? Width : Height) * 0.45)); }
        }

        void PeekTween(Point to, double seconds, PeekPhase then, double waitAfter)
        {
            tweenFrom = Location;
            tweenTo = to;
            peekPhase = PeekPhase.Moving;
            phaseStart = Now;
            phaseLength = seconds;
            phaseAfterTween = then;
            waitAfterTween = waitAfter;
        }

        void PeekabooTick(double now)
        {
            double t = now - phaseStart;
            switch (peekPhase)
            {
                case PeekPhase.Moving:
                {
                    double p = Math.Min(1, t / phaseLength);
                    double e = 1 - Math.Pow(1 - p, 3); // ease out
                    MoveTo((int)Math.Round(tweenFrom.X + (tweenTo.X - tweenFrom.X) * e),
                           (int)Math.Round(tweenFrom.Y + (tweenTo.Y - tweenFrom.Y) * e));
                    if (p >= 1)
                    {
                        peekPhase = phaseAfterTween;
                        phaseStart = now;
                        phaseLength = waitAfterTween;
                    }
                    break;
                }
                case PeekPhase.Hidden:
                    if (t < phaseLength) break;
                    if (CursorNear(80))
                    {
                        phaseStart = now; // someone's lurking - wait until the coast is clear
                        phaseLength = 1;
                        break;
                    }
                    PeekTween(PeekPosition(PeekAmount), 0.35, PeekPhase.Peeking, RandomBetween(1.0, 2.2));
                    break;
                case PeekPhase.Peeking:
                    if (CursorNear(40)) // shy! duck back quickly
                        PeekTween(PeekPosition(PeekSliver), 0.12, PeekPhase.Hidden, RandomBetween(2.0, 4.0));
                    else if (t >= phaseLength)
                        PeekTween(PeekPosition(PeekSliver), 0.3, PeekPhase.Hidden, RandomBetween(1.5, 4.0));
                    break;
            }
        }

        bool CursorNear(int margin)
        {
            Rectangle r = Bounds;
            r.Inflate(margin, margin);
            return r.Contains(Cursor.Position);
        }

        // ---- Rainbow and colour -------------------------------------------------

        bool rainbow
        {
            get { return colour == RainbowColour; }
        }

        void SetColour(int value)
        {
            colour = value;
            UpdateFxTimer();
            if (UpdateColorState()) Render();
        }

        // Rainbow also spins the image's own hues; the solid colours are a plain tint.
        void CurrentColor(double now, out float hue, out float tint, out bool rotateHues)
        {
            rotateHues = false;
            if (motion == Motion.Dvd && now < celebrateUntil) { hue = (float)(now * 720 % 360); tint = 0.7f; rotateHues = true; }
            else if (rainbow) { hue = (float)(now * 90 % 360); tint = 0.5f; rotateHues = true; }
            else if (motion == Motion.Dvd && dvdColour >= 0) { hue = ColourHues[dvdColour]; tint = ColourTint; }
            else if (colour >= 0) { hue = ColourHues[colour]; tint = ColourTint; }
            else { hue = 0; tint = 0; }
        }

        // Returns true when the colour has drifted far enough from what's on screen to redraw.
        bool UpdateColorState()
        {
            float hue, tint;
            bool rotateHues;
            CurrentColor(Now, out hue, out tint, out rotateHues);
            float drift = Math.Abs(hue - renderHue);
            drift = Math.Min(drift, 360 - drift);
            if (tint == renderTint && rotateHues == renderRotatesHues && drift < 4) return false;
            renderHue = hue;
            renderTint = tint;
            renderRotatesHues = rotateHues;
            return true;
        }

        void ApplyColorEffect()
        {
            if (renderTint == 0) drawAttrs.ClearColorMatrix();
            else drawAttrs.SetColorMatrix(ColorShift(renderRotatesHues ? renderHue : 0, renderHue, renderTint));
        }

        // Rotates the image's hues by `rotateDegrees` and blends in a tint of `tintHue` (so
        // black-and-white images change colour too). Alpha is left untouched.
        static ColorMatrix ColorShift(float rotateDegrees, float tintHue, float tint)
        {
            double a = rotateDegrees * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
            // Standard hue-rotation matrix (as in SVG's feColorMatrix), indexed [output, input].
            double[,] rot =
            {
                { 0.213 + c * 0.787 - s * 0.213, 0.715 - c * 0.715 - s * 0.715, 0.072 - c * 0.072 + s * 0.928 },
                { 0.213 - c * 0.213 + s * 0.143, 0.715 + c * 0.285 + s * 0.140, 0.072 - c * 0.072 - s * 0.283 },
                { 0.213 - c * 0.213 - s * 0.787, 0.715 - c * 0.715 + s * 0.715, 0.072 + c * 0.928 + s * 0.072 }
            };
            float[] color = HueToRgb(tintHue);
            float[] luma = { 0.299f, 0.587f, 0.114f };

            ColorMatrix m = new ColorMatrix(); // identity; GDI+ indexes it [input, output]
            for (int input = 0; input < 3; input++)
                for (int output = 0; output < 3; output++)
                    m[input, output] = (1 - tint) * (float)rot[output, input] + tint * luma[input] * color[output];
            return m;
        }

        static float[] HueToRgb(float hue)
        {
            float h = (hue % 360 + 360) % 360 / 60f;
            float f = h - (float)Math.Floor(h), q = 1 - f;
            switch ((int)h)
            {
                case 0: return new[] { 1f, f, 0f };
                case 1: return new[] { q, 1f, 0f };
                case 2: return new[] { 0f, 1f, f };
                case 3: return new[] { 0f, q, 1f };
                case 4: return new[] { f, 0f, 1f };
                default: return new[] { 1f, 0f, q };
            }
        }

        // ---- Multiply -----------------------------------------------------------

        void Multiply()
        {
            Rectangle b = RestBounds;
            PointF center = new PointF(b.X + b.Width / 2f, b.Y + b.Height / 2f);
            Rectangle area = Screen.FromRectangle(b).WorkingArea;
            double radius = Math.Max(b.Width, b.Height) * 1.1 + 20;
            double start = rng.NextDouble() * Math.PI * 2;

            for (int i = 0; i < MultiplyCount; i++)
            {
                // Spread evenly around a circle with a little randomness, kept on this screen.
                double angle = start + i * 2 * Math.PI / MultiplyCount + (rng.NextDouble() - 0.5) * 0.5;
                double r = radius * (0.85 + rng.NextDouble() * 0.3);
                float x = (float)Clamp(center.X + Math.Cos(angle) * r, area.Left + b.Width / 2.0, area.Right - b.Width / 2.0);
                float y = (float)Clamp(center.Y + Math.Sin(angle) * r, area.Top + b.Height / 2.0, area.Bottom - b.Height / 2.0);

                // Each window needs its own Image, since GIF frames are selected per instance.
                Image copyImage;
                try { copyImage = Program.LoadImage(path); }
                catch (Exception) { copyImage = (Image)image.Clone(); }

                FloatForm copy = new FloatForm(copyImage, path, this, new PointF(x, y));
                Program.Track(copy);
                copy.Show();
            }
        }

        Rectangle SpawnBounds(double p)
        {
            double travel = 1 - Math.Pow(1 - p, 3);                       // fly out fast, then slow
            double grow = 1 - Math.Pow(1 - Math.Min(1, p / 0.3), 2);      // pop up to full size early
            double scale = 0.25 + 0.75 * grow;
            double hop = Math.Abs(Math.Sin(p * Math.PI * 3)) * Math.Pow(1 - p, 2) * spawnSize.Height * 0.5; // three shrinking hops
            double cx = spawnFrom.X + (spawnTo.X - spawnFrom.X) * travel;
            double cy = spawnFrom.Y + (spawnTo.Y - spawnFrom.Y) * travel - hop;
            int w = Math.Max(1, (int)Math.Round(spawnSize.Width * scale));
            int h = Math.Max(1, (int)Math.Round(spawnSize.Height * scale));
            return new Rectangle((int)Math.Round(cx - w / 2.0), (int)Math.Round(cy - h / 2.0), w, h);
        }

        void SpawnTick(double now)
        {
            double p = Math.Min(1, (now - spawnStart) / SpawnDuration);
            Rectangle b = SpawnBounds(p);
            Native.SetWindowPos(Handle, IntPtr.Zero, b.X, b.Y, b.Width, b.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            if (p >= 1)
            {
                spawning = false;
                UpdateFxTimer();
            }
        }

        // ---- Helpers ------------------------------------------------------------

        static double Clamp(double v, double lo, double hi)
        {
            return hi < lo ? lo : Math.Max(lo, Math.Min(hi, v));
        }

        static double RandomBetween(double lo, double hi)
        {
            return lo + rng.NextDouble() * (hi - lo);
        }
    }
}

// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Namespace HopelessWorlds; it logs
// through WLog, which each plugin points at its own log.
//
// 2026-10-31 PARTICLES UNDER WATER, AFTER THE OWNER'S SUBNAUTICA CLIP (owner: "could we also add some of the particle effects you
// see in the video?"), AND ONLY ON THE GPU (owner, 13:42: "It should only be on the gpu because that is where the shaders live").
// Every speck, flake and bubble is made by the water shader (BillboardWater.hlsli HW_UnderParticles) from one full-screen sprite
// a frame (marker -6.25). The game thread only works out the constants below -- no per-particle work at all. Revale's motes, which
// the game thread used to place and submit one by one (~180 sprites a frame), are drawn by the same shader now, with his rules.
// Measured on the clip's frames (scratchpad sub/p17.3, p18.3, p19.5; pv/measure.py): 260-360 visible specks, ~3 px each at 640
// wide, ~28 grey levels over the water behind them. The density (PerCellT x DensityK), size (shader HW_P_SIZE) and light
// (HW_P_BRIGHT) were swept on the same code path against those numbers.
//   constants  Color.xyz the camera in the motes' frame (the world moved by the water's current: MoteShift; modulo 1024 m),
//              Color.w motes per 1.5 m cell (by the water's type); Reflectivity the eye's depth; Normal0 up x (1 + /water motes);
//              UV (swim speed, negative standing on the bed; the body's middle from the camera, PackBody)
// 2026-10-31 THE BODY, NOT THE CAMERA (owner: "Stop attatching to the camera and attach effects that are meant to be linked to the
// charactter to the correct location"). The breath has its own full-screen sprite (BodyMarker -6.32, shader HW_UnderBody): it leaves
// the MOUTH (the head matrix -- the model's HeadDummy, <HeadBone> in Characters.sbc -- + back x MouthBack + down x MouthDown), frozen in
// the world at the burst; the flecks stir round the body's middle (feet + up x BodyMid). First and third person alike.
// Owner, 15:51: "my player model also doesnt have tanks at the moment" -- so no pack and no suit puff: with the helmet SHUT nothing
// leaves the suit. A closed-circuit breathing loop releases no exhaust bubbles (US Navy Diving Manual Rev. 7, closed-circuit
// rebreathers; the NASA EMU's portable life support recirculates and scrubs its oxygen in a closed loop).
// /water particles on|off|N (and /hydro particles) scale or stop it for the run; default ON.
using System;
using System.Diagnostics;
using VRageMath;

namespace HopelessWorlds
{
    internal static class UnderParticles
    {
        internal static bool Enabled = true;
        // 2026-10-31 SUN SHAFTS, drawn by the same sprite's shader (HW_UnderShafts; owner: "sun shafts from the video would also be a nice
        // addition"). The game thread only adds their gain to Color.w (+ 8 x gain x 50); the CPU shaft billboards (VolumeLook) stand down.
        internal static bool ShaftsOn = true;
        internal static float ShaftScale = 1f;             // /water shafts N (0.25..3)
        internal static int ShaftCode { get { return ShaftsOn ? (int)Math.Round(Math.Max(0f, Math.Min(3f, ShaftScale)) * 50) : 0; } }
        // 2026-10-31 (owner: "Im not seing sun shafts at any setting"): a shaft is sunlight scattered by the water itself, so it takes the
        // water's RECORDED beam attenuation (c = 4.8 / the natural sight: Pitarch 2019 + Aas 2014 + Zaneveld & Pegau 2003), not the
        // gameplay fog's: at the owner's 500 m sight the fog's c is 0.0096 /m, 27x under the warm sea's 0.26, and the shafts vanished.
        // The water's type rides in the shaft code (+ 256 x type); the shader's HW_SHAFT_C table holds each type's c (OpticsCheck: equal).
        // 2026-10-31 stage 1: the type rides along even with the shafts off -- the marine snow (HW_SN_L) and the night glow (HW_BL_SHARE) read it.
        internal static int ShaftWord(WaterType t) { return ShaftCode + 256 * (int)t; }
        /// <summary>Whether the one full-screen sprite has anything to draw (motes or shafts).</summary>
        internal static bool Any(float moteGain) { return (Enabled && moteGain > 0) || ShaftsOn; }
        internal static float Scale = 1f;                  // /water particles N: x the mote density (0.25..3)
        internal const float Marker = -6.25f;              // the shader's branch (HW_VisualSprite)
        // 2026-10-31 (owner: "I still dont see the light shafts"): the shafts were added inside the particle sprite as light with NO alpha;
        // that sprite goes through the game's weighted transparency, which weights by alpha, so the shafts were thrown away (the motes,
        // with alpha, showed). They go in their own full-screen sprite through the shafts' ADDITIVE path (AdditiveBottom, Pixels' hwShaft
        // band -6.5..-5.0, outside the particle band -6.4..-6.1), as Revale's CPU shafts did.
        internal const float ShaftMarker = -6.45f;
        internal const float BodyMarker = -6.32f;          // the breath / puff sprite (HW_UnderBody); inside Pixels' particle band, never a shaft
        // where the breath leaves the body, MEASURED on the game's SE_astronaut_LOD0.mwm in its rest pose (astronaut/tools/astrorender):
        // HeadDummy (the head matrix) at (0, 1.630, -0.200) m, the face's lips at y 1.56-1.58 m with their front at z -0.106..-0.110 m
        // (the nose at 1.60-1.62 m, z -0.13), the body facing -Z: the mouth is 0.06 m under and 0.09 m behind the head matrix. BodyMid
        // is half the 1.8 m body (CHOSEN).
        internal const double MouthBack = 0.09, MouthDown = 0.06, BodyMid = 0.9;

        // motes per 1.5 m cell by type x DensityK: clear seas fewer, the murky waters more (CHOSEN order; DensityK from the sweep)
        static readonly float[] PerCellT = { 0.45f, 0.6f, 1.3f, 0.7f, 0.5f, 1.4f, 1.6f, 1.5f, 1.7f };
        internal const float DensityK = 3.5f;
        internal static float MotePerCell(Optics o) { return Enabled ? Math.Max(0f, Math.Min(5f, PerCellT[(int)o.Type] * DensityK * Scale)) : 0f; }

        static Vector3D _shift;                            // the water's drift, integrated
        static double _shiftTime = double.NaN;
        /// <summary>The motes' frame: moved by the water's current each frame (Hydro's columns flow; Water's lakes are still).</summary>
        internal static Vector3D MoteShift(Vector3D current, double time)
        {
            double dt = double.IsNaN(_shiftTime) ? 0 : time - _shiftTime;
            if (dt < 0 || dt > 0.25) dt = 0;
            _shiftTime = time;
            if (current.LengthSquared() < 25) _shift += current * dt;   // a sane current (< 5 m/s)
            return _shift;
        }

        internal const double Wrap = 1024;
        static double Mod(double x) { return x - Wrap * Math.Floor(x / Wrap); }

        // breath (CHOSEN): an open-helmet swimmer breathes out every 3-5 s; the sealed suit vents a puff every 6.5-8 s
        internal const double BreathEvery = 4.0, PuffEvery = 6.5;
        static double _lastBurst = -1e9, _nextBurst;
        static bool _lastSealed;
        static Vector3D _burstAt;                          // where the last burst left the body, in the world (frozen)
        internal static Vector3D LastBurstAt { get { return _burstAt; } }
        internal static int Bursts;
        static double U(int i) { double n = Math.Sin(i * 127.1 + 311.7) * 43758.5453; return n - Math.Floor(n); }

        /// <summary>Seconds since the last breath (+1000 if it came from the sealed suit), 99 for none in the last 8 s.</summary>
        internal static float BreathSince(double time, bool helmetClosed, double headDepth) { return BreathSince(time, helmetClosed, headDepth, Vector3D.Zero, Vector3D.Zero); }
        /// <summary>The same, and where a new burst leaves the body: the visor's front (open) or the pack (sealed), in the world.</summary>
        internal static float BreathSince(double time, bool helmetClosed, double headDepth, Vector3D visorWorld, Vector3D packWorld)
        {
            bool open = !helmetClosed && headDepth > 0.08, shut = false;   // 2026-10-31: the sealed suit breathes in a closed loop -- no puff (header)
            if (Enabled && (open || shut) && time >= _nextBurst)
            {
                Bursts++;
                _lastBurst = time; _lastSealed = shut; _burstAt = shut ? packWorld : visorWorld;
                _nextBurst = time + (open ? BreathEvery : PuffEvery) + 1.5 * U(Bursts);
            }
            else if (!open && !shut) _nextBurst = Math.Max(_nextBurst, time + 0.5);
            double since = time - _lastBurst;
            if (since < 0 || since >= 8) return 99f;
            return (float)(since + (_lastSealed ? 1000 : 0));
        }

        /// <summary>The body's middle from the camera in one float: 3 x 8 bits of 5 cm over +-6.4 m (exact in a float's 24-bit
        /// mantissa); -1 for no body or a body farther than that (no flecks then).</summary>
        internal static float PackBody(Vector3D rel)
        {
            double qx = Math.Round((rel.X + 6.4) / 0.05), qy = Math.Round((rel.Y + 6.4) / 0.05), qz = Math.Round((rel.Z + 6.4) / 0.05);
            if (qx < 0 || qy < 0 || qz < 0 || qx > 255 || qy > 255 || qz > 255) return -1f;
            return (float)(qx + 256 * qy + 65536 * qz);
        }
        internal static Vector3D UnpackBody(float code)
        {
            double qz = Math.Floor(code / 65536.0), qy = Math.Floor((code - qz * 65536) / 256.0), qx = code - qz * 65536 - qy * 256;
            return new Vector3D(qx, qy, qz) * 0.05 - new Vector3D(6.4);
        }
        /// <summary>Octahedral encoding of a unit vector in two floats (the shader's HW_OctUp).</summary>
        internal static Vector2 Oct(Vector3D v)
        {
            v.Normalize();
            double s = Math.Abs(v.X) + Math.Abs(v.Y) + Math.Abs(v.Z);
            double x = v.X / s, y = v.Y / s;
            if (v.Z < 0) { double ox = (1 - Math.Abs(y)) * (x >= 0 ? 1 : -1), oy = (1 - Math.Abs(x)) * (y >= 0 ? 1 : -1); x = ox; y = oy; }
            return new Vector2((float)x, (float)y);
        }

        static double _lastSince = 99; internal static double BurstFromCamera; internal static bool ThirdPerson; internal static Vector3D LastBodyRel, LastVisorRel, LastPackRel;
        /// <summary>This frame's constants (everything the shader takes). eye: the camera; up: the water's up there. body: the
        /// character's middle in the world (null: none); visor / pack: where a breath / the suit's puff would leave the body.</summary>
        internal static void Constants(Vector3D eye, Vector3D up, double eyeDepth, Vector3D current, double time, Optics o, float moteGain,
                                       double swimSpeed, bool standing, bool helmetClosed, double headDepth,
                                       out Vector4 color, out Vector3 normal, out Vector2 uv, out float reflectivity,
                                       Vector3D? body = null, Vector3D visor = default(Vector3D), Vector3D pack = default(Vector3D))
        {
            Vector3D f = eye - MoteShift(current, time);
            color = new Vector4((float)Mod(f.X), (float)Mod(f.Y), (float)Mod(f.Z), (moteGain > 0 ? MotePerCell(o) : 0f) + 8f * ShaftWord(o.Type));
            normal = (Vector3)(Vector3D.Normalize(up) * (1 + Math.Max(0, moteGain)));
            LastBodyRel = body.HasValue ? body.Value - eye : Vector3D.Zero; LastVisorRel = visor - eye; LastPackRel = pack - eye;
            ThirdPerson = body.HasValue && LastVisorRel.Length() > 0.5;
            uv = new Vector2((float)(standing ? -swimSpeed : swimSpeed), body.HasValue ? PackBody(body.Value - eye) : -1f);
            reflectivity = (float)Math.Max(-10000, Math.Min(10000, eyeDepth));   // signed: negative above the water (third person)
            _lastSince = body.HasValue ? BreathSince(time, helmetClosed, headDepth, visor, pack) : 99;
            Events(time, body, up, headDepth, standing, swimSpeed, o);   // Update the entry, jetpack and tool effects.
        }

        /// <summary>The breath / puff sprite's constants (call after Constants): false when no burst is in the air (nothing to send).</summary>
        internal static bool BodyConstants(Vector3D eye, Vector3D up, double eyeDepth, out Vector4 color, out Vector2 uv, out float reflectivity)
        {
            Vector3D at = _burstAt - eye; BurstFromCamera = at.Length();
            color = new Vector4((float)at.X, (float)at.Y, (float)at.Z, (float)_lastSince);
            uv = Oct(up);
            reflectivity = (float)Math.Max(-10000, Math.Min(10000, eyeDepth));   // signed: negative above the water (third person)
            return Enabled && _lastSince < 99 && at.LengthSquared() < 400 * 400;
        }

        // ---------------------------------------------------------------- 2026-10-31 STAGE 2: EVENTS FROM THE BODY (GPU drawn)
        // One sprite per event (EventMarker -6.18, shader HW_UnderEvent): Color.xyz where it happened, from the camera (frozen in the world);
        // Color.w seconds since + 100 x the kind (1 the entry burst, 3 the jet, 4 a tool); uv the water's up (octahedral); Reflectivity the eye's
        // depth; Normal0 (strength, the grains' settling speed m/s, the water's type). The game thread keeps 5 events; nothing per particle.
        // ENTRY BURST: the body breaks through the surface going down faster than EntryMin. Air comes down with it: an air cavity forms when the
        // Froude number U^2 / (g R) passes 4 and pinches off 2.2 sqrt(R / g) later (Aristoff, Truscott, Techet & Bush 2010 -- the same law as
        // Splashes' jet), leaving a cloud of bubbles that rises as the breath does (Clift et al. 1978; Davies & Taylor 1950). The strength is U.
        internal const float EventMarker = -6.18f;
        internal const double EntryMin = 1.0, BodyR = 0.25;
        internal static double SettleSpeed(double d) { return SettleSpeed(d, 1.65); }
        /// <summary>Ferguson & Church 2004 for a grain of submerged specific gravity R (quartz 1.65; steel 6.85 = 7.85 - 1).</summary>
        internal static double SettleSpeed(double d, double R) { const double g = 9.81, nu = 1.0e-6; return R * g * d * d / (18 * nu + Math.Sqrt(0.75 * 1.0 * R * g * d * d * d)); }
        internal const double EntryLife = 8;
        struct Ev { public Vector3D At; public double T; public int Kind; public float Strength, Settle, Type; public Vector3D Vel; }
        static readonly Ev[] _ev = new Ev[7];              // [0] the entry burst, [1..4] reserved, [5] the jetpack (stage 3), [6] a hand tool (stage 4)
        // 2026-10-31 STAGE 4: HAND TOOLS UNDER WATER (HW_UnderEvent kind 4). The caller sets ToolKind (1 welder, 2 grinder, 3 hand drill) and
        // ToolAt (its muzzle, MyEngineerToolBase/MyHandDrill.GetMuzzlePosition) while the tool works on something (HasHitBlock /
        // IsDrillingAnObject). Welding: the arc's gas leaves as bubbles 14-19 times a second (wet welding high-speed imaging, Welding
        // Journal 2020, 99:28), and the arc lights the water (an additive sprite, ArcMarker). Grinding: steel dust, settling at the
        // natural-grain speed of 50 um steel (R 6.85) -- no sparks: water quenches them at once. Drilling: rock dust (30 um quartz).
        internal static int ToolKind; internal static Vector3D ToolAt;
        internal const double ToolLife = 10, SteelD = 50e-6, RockDustD = 30e-6;
        internal const float ArcMarker = -5.95f;
        static double _toolOffAt = double.NaN; internal static int ToolStarts;
        // 2026-10-31 STAGE 3: the jetpack's bubbles (drawn by the shader, HW_UnderEvent kind 3; the game thread's 16 sprites stand down).
        // The caller sets these before Constants: whether the jet runs, and where the pack is (Revale's: feet + up 1.32 m + back 0.26 m).
        internal static bool JetRunning; internal static Vector3D JetPack;
        internal static double JetThrust, JetThrustMax;      // the jetpack's FinalThrust (N), for the probe: the 1 N gate is CHOSEN until a log measures it
        internal const double JetLife = 8;
        static double _jetOffAt = double.NaN; internal static int JetStarts;
        static Vector3D _lastBody; static double _lastBodyT = double.NaN, _lastHeadDepth = -1;
        internal static int Entries; internal static double LastEntrySpeed;
        internal static Vector3D? BodyVelocity;           // set by the caller before Constants: the character's velocity (m/s)
        /// <summary>Each frame (game-free): looks for new water effects from the body's own path. body: the body's middle (null: none).</summary>
        internal static void Events(double time, Vector3D? body, Vector3D up, double headDepth, bool standing, double speed, Optics o)
        {
            if (!body.HasValue || !Enabled) { _lastBodyT = double.NaN; _lastHeadDepth = headDepth; return; }
            Vector3D b = body.Value;
            Vector3D vel = BodyVelocity ?? Vector3D.Zero;
            double dt = double.IsNaN(_lastBodyT) ? 1e9 : time - _lastBodyT;
            // the body's own velocity when the caller has it (this runs only while the camera is under water, so the frames before the
            // entry are not seen here); else from its path
            double down = BodyVelocity.HasValue ? -Vector3D.Dot(BodyVelocity.Value, up) : dt > 1e-4 && dt < 0.25 ? -Vector3D.Dot(b - _lastBody, up) / dt : 0;
            BodyVelocity = null;
            bool wasUnder = dt < 0.25 && _lastHeadDepth > 0.08, isUnder = headDepth > 0.08;   // a gap: he was out of the water (or out of view)
            if (!wasUnder && isUnder && down > EntryMin)
            {
                Entries++; LastEntrySpeed = down;
                _ev[0] = new Ev { At = b, T = time, Kind = 1, Strength = (float)down, Settle = 0, Type = (float)o.Type };
            }
            // the jetpack: while it runs under water the event follows the pack; when it stops, the bubbles already out keep rising
            if (JetRunning && isUnder)
            {
                if (_ev[5].Kind != 3 || !double.IsNaN(_jetOffAt)) JetStarts++;
                _jetOffAt = double.NaN;
                _ev[5] = new Ev { At = JetPack, T = time, Kind = 3, Strength = 0, Settle = 0, Type = (float)o.Type, Vel = vel };
            }
            else if (_ev[5].Kind == 3 && double.IsNaN(_jetOffAt)) _jetOffAt = time;
            JetRunning = false;
            if (ToolKind > 0 && isUnder)
            {
                if (_ev[6].Kind != 4 || !double.IsNaN(_toolOffAt) || (int)_ev[6].Strength != ToolKind) ToolStarts++;
                _toolOffAt = double.NaN;
                double settle = ToolKind == 2 ? SettleSpeed(SteelD, 6.85) : ToolKind == 3 ? SettleSpeed(RockDustD, 1.65) : 0;
                _ev[6] = new Ev { At = ToolAt, T = time, Kind = 4, Strength = ToolKind, Settle = (float)settle, Type = (float)o.Type };
            }
            else if (_ev[6].Kind == 4 && double.IsNaN(_toolOffAt)) _toolOffAt = time;
            ToolKind = 0;
            _lastBody = b; _lastBodyT = time; _lastHeadDepth = headDepth;
        }
        /// <summary>Event i's sprite constants; false when it is over or too far (nothing to send).</summary>
        internal static bool EventConstants(int i, Vector3D eye, Vector3D up, double eyeDepth, double time, out Vector4 color, out Vector2 uv, out float reflectivity, out Vector3 normal)
        {
            var e = _ev[i]; double since = time - e.T;
            Vector3D at = e.At - eye;
            if (e.Kind == 3) since = double.IsNaN(_jetOffAt) ? 0 : time - _jetOffAt;   // the jet: seconds since it stopped
            if (e.Kind == 4) since = double.IsNaN(_toolOffAt) ? 0 : time - _toolOffAt;  // the tool: the same
            color = new Vector4((float)at.X, (float)at.Y, (float)at.Z, (float)(Math.Max(0, since) + 100 * e.Kind));
            uv = Oct(up); reflectivity = (float)Math.Max(-10000, Math.Min(10000, eyeDepth));   // signed: negative above the water (third person)
            normal = e.Kind == 3 ? (Vector3)e.Vel : new Vector3(e.Strength, e.Settle, e.Type);
            double life = e.Kind == 1 ? EntryLife : e.Kind == 3 ? JetLife : ToolLife;
            return Enabled && e.Kind > 0 && since >= 0 && since < life && at.LengthSquared() < 60 * 60;
        }
        internal static void ClearEvents() { for (int i = 0; i < _ev.Length; i++) _ev[i] = new Ev(); _jetOffAt = double.NaN; _toolOffAt = double.NaN; }
        internal const int EventCount = 7;
        /// <summary>Whether the welder's arc burns under water now (the caller then sends event 6 again as the additive ArcMarker sprite).</summary>
        internal static bool ArcBurning { get { return Enabled && _ev[6].Kind == 4 && (int)_ev[6].Strength == 1 && double.IsNaN(_toolOffAt); } }

        // ---------------------------------------------------------------- 2026-10-31 THIRD PERSON, THE CAMERA ABOVE THE WATER
        // Owner: "everything needs to work in 3rd person as well". With the camera over the water and the body in it, every sprite is still
        // sent: Reflectivity carries the eye's SIGNED depth (negative: its height over the body's water), and the shader bends each view ray
        // into the water at the surface (Snell, n 1.333), takes the surface's Fresnel transmission (Schlick 1994, F0 0.020) and the water's
        // fog over the path under it. The frame's fog is the AIR's then, so the water's own light and density ride in each sprite's
        // SoftParticleDistanceScale (free on these sprites: the patched path never soft-fades them) as LookCode -- 1 means "read the frame's
        // fog" (the camera is in the water). The light is what WaterOptics.Underwater gives at the body's depth, in the surface's hue.
        internal static float LookCode = 1f;
        /// <summary>A water look in one float (an integer under 2^24): luminance 8 bits (log2, 1/1024..16), r/L and b/L 6 bits each
        /// (0..4), the density 4 bits (log2, 1/1024..2); 2 + that.</summary>
        internal static float EncodeLook(double r, double g, double b, double density)
        {
            double L = Math.Max(1e-6, 0.2126 * r + 0.7152 * g + 0.0722 * b);
            int lq = (int)Math.Round(Math.Max(0, Math.Min(1, (Math.Log(L, 2) + 10) / 14)) * 255);
            int qr = (int)Math.Round(Math.Max(0, Math.Min(4, r / L)) / 4 * 63), qb = (int)Math.Round(Math.Max(0, Math.Min(4, b / L)) / 4 * 63);
            int dq = (int)Math.Round(Math.Max(0, Math.Min(1, (Math.Log(Math.Max(1e-6, density), 2) + 10) / 11)) * 14);
            return 2f + lq + 256f * (qr + 64 * (qb + 64 * dq));
        }
        internal static void DecodeLook(float code, out double r, out double g, out double b, out double density)
        {
            double c = Math.Round(code) - 2, lq = c % 256, rest = Math.Floor(c / 256), qr = rest % 64, qb = Math.Floor(rest / 64) % 64, dq = Math.Floor(rest / 4096);
            double L = Math.Pow(2, lq / 255 * 14 - 10);
            r = qr / 63 * 4 * L; b = qb / 63 * 4 * L; g = Math.Max(0, (L - 0.2126 * r - 0.0722 * b) / 0.7152);
            density = Math.Pow(2, dq / 14 * 11 - 10);
        }
        /// <summary>The body's water as the camera above it should see it: WaterOptics.Underwater at the body's depth, in the water's hue.</summary>
        internal static float AboveLook(Optics o, double depthM, double sunUp, double sunIntensity, double scattered, double loss)
        {
            double day = Math.Max(0.05, Math.Min(1, (sunUp + 0.1) / 0.4)), bright, density;
            WaterOptics.Underwater(o, depthM, day, sunUp, sunIntensity, 1, scattered, loss, out bright, out density);
            Vector3 h = WaterOptics.UnderHue(o);
            double lum = Math.Max(1e-9, 0.2126 * h.X + 0.7152 * h.Y + 0.0722 * h.Z), k = bright / lum;
            return EncodeLook(h.X * k, h.Y * k, h.Z * k, density);
        }
        /// <summary>The camera's signed depth in the body's water: + under, - over (its height above the surface over the body).</summary>
        internal static double SignedEyeDepth(Vector3D eye, Vector3D bodyPoint, double bodyDepth, Vector3D up)
        {
            up.Normalize();
            return Vector3D.Dot(bodyPoint + up * bodyDepth - eye, up);
        }
        internal static int AboveFrames;

        /// <summary>A bubble's brightness (white x this): a bubble mirrors the water's light, never white at night (Revale's
        /// ambient and jetpack bubbles; the shader's breath uses the same rule).</summary>
        internal static float BubbleLight() { return (float)Math.Max(0.25, Math.Min(1.0, 0.3 + WaterOptics.FrameLight * 5)); }

        // ---------------------------------------------------------------- the probe: the game thread's cost of all of this
        static readonly Stopwatch _clock = Stopwatch.StartNew();
        static double _msSum, _msWorst, _nextLog = 10; static int _frames;
        internal static long Begin() { return _clock.ElapsedTicks; }
        /// <summary>After the frame's constants are set and the one sprite sent: adds its cost; every 10 s under water, one log line.</summary>
        internal static void End(long t0, Optics o, Vector4 color, Vector2 uv, double time)
        {
            double ms = (_clock.ElapsedTicks - t0) * 1000.0 / Stopwatch.Frequency;
            _msSum += ms; if (ms > _msWorst) _msWorst = ms; _frames++;
            if (time < _nextLog) return;
            if (time > _nextLog + 60) _nextLog = time;
            _nextLog = time + 10;
            WLog.Line(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "particles under water (GPU): {0}, type {1}, events: {15} entries (last {16:0.0} m/s), jet {17} ({18} starts; thrust now {21:0.0} N, highest {22:0.0} N), tool {19} ({20} starts), {2:0.00} motes a cell, shafts {10} (code {11}, fade 1/c {12:0.0} m, gone by c t = 7: {13:0.0} m), light {3:0.000}, swim {4:0.00} m/s{5}, breath {6}; {14}; game thread {7:0.0000} ms a frame (worst {8:0.000}) over {9} frames",
                Enabled ? "ON" + (Scale != 1 ? " x" + Scale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "") : "OFF",
                o.Type, color.W - 8f * ShaftWord(o.Type), WaterOptics.FrameLight, Math.Abs(uv.X), uv.X < 0 ? " (standing)" : "",
                _lastSince >= 99 ? "none" : (_lastSince >= 1000 ? "suit puff " + (_lastSince - 1000).ToString("0.0") : _lastSince.ToString("0.0")) + " s ago (" + Bursts + " so far)",
                _frames > 0 ? _msSum / _frames : 0, _msWorst, _frames,
                ShaftsOn ? "ON x" + ShaftScale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "OFF", ShaftCode,
                WaterOptics.FrameDensity > 0 ? 1 / WaterOptics.FrameDensity : 0, WaterOptics.FrameDensity > 0 ? Math.Min(60, 7 / WaterOptics.FrameDensity) : 0,
                string.Format(System.Globalization.CultureInfo.InvariantCulture, "anchors from the camera ({0} person): body {1:0.00} m, mouth {2:0.00} m, last burst at {3:0.00} m",
                    ThirdPerson ? "third" : "first", LastBodyRel.Length(), LastVisorRel.Length(), BurstFromCamera), Entries, LastEntrySpeed, _ev[5].Kind == 3 ? (double.IsNaN(_jetOffAt) ? "running" : "stopped") : "none", JetStarts, _ev[6].Kind == 4 ? new[] { "", "welder", "grinder", "drill" }[(int)_ev[6].Strength] + (double.IsNaN(_toolOffAt) ? " working" : " stopped") : "none", ToolStarts, JetThrust, JetThrustMax));
            JetThrustMax = 0;
            _msSum = 0; _msWorst = 0; _frames = 0;
        }
    }
}

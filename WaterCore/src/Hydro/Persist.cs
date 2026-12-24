// THE WATER IS SAVED WITH THE WORLD. Game-free except for where the file goes (HydroSession).
//
// 2026-10-31 (Revale's Torch playtest gap list, must-ship 3: "Hydro's water lives in the instance folder, not the world -- copy the world
// to another server and the rivers are gone"): the file now goes INTO the save folder, <save>\HopelessHydro.hydro, so it travels with
// the world (a copy, a backup, a world moved to the Torch host). A world saved by an older build has its water at the old place below:
// it is read from there once, copied into the save folder at once, and written there from then on (the old file is left alone).
// (Below: the old place, as written up to 2026-10-30.)
//
// When the game saves (MySessionComponentBase.SaveData; the game sets MySession.CurrentPath to the save's
// own folder before it calls it -- read from MySession.Save in Sandbox.Game IL, 2026-10-16), the region is
// written to the plugin's own folder, one file per save folder: %AppData%\SpaceEngineers\HopelessHydro\
// worlds\<sha1 of the save folder>.hydro. The save folder itself is not touched (a plugin's files live
// under a path the plugin owns), and loading a save finds the water that save was made with.
//
// What is kept: the planet and the anchor (so the square is the same square), every column's water to the
// tick, the face velocities, the ledger (poured / drained), and every source. Not kept: the ground -- it is
// read again from the planet when the world loads, tile by tile, so a world changed outside the game is
// read as it is now. Water in a column waits (Basin.Known) until its ground has been read.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using VRageMath;

namespace HopelessHydro
{
    /// <summary>2026-10-31: where a world's water file is (game-free; test/TorchCheck).
    /// v0.2.28: moved from the save-folder root (which MySessionSnapshot.Save deletes) into Storage/Tidewright/,
    /// a stable subdirectory that survives saves and does not depend on assembly identity.</summary>
    internal static class PersistPath
    {
        internal const string FileName = "Tidewright.Hydro.bin";
        const string LegacyRootName = "HopelessHydro.hydro";

        /// <summary>In the save folder's Storage/Tidewright/ subdirectory (from v0.2.28).</summary>
        internal static string InWorld(string save)
        {
            if (string.IsNullOrEmpty(save)) return null;
            string dir = Path.Combine(save, "Storage", "Tidewright");
            try { Directory.CreateDirectory(dir); } catch (Exception) { }
            return Path.Combine(dir, FileName);
        }

        /// <summary>The old place: the plugin's folder, worlds\&lt;sha1 of the save folder&gt;.hydro (up to 2026-10-30).</summary>
        internal static string Legacy(string save, string pluginFolder)
        {
            if (string.IsNullOrEmpty(save) || string.IsNullOrEmpty(pluginFolder)) return null;
            string key;
            using (var sha = System.Security.Cryptography.SHA1.Create())
                key = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(save).TrimEnd('\\', '/').ToLowerInvariant()))).Replace("-", "").Substring(0, 16).ToLowerInvariant();
            return Path.Combine(Path.Combine(pluginFolder, "worlds"), key + ".hydro");
        }

        /// <summary>The old world-root location (2026-10-31 to v0.2.27, deleted by MySessionSnapshot.Save).</summary>
        static string LegacyWorldRoot(string save) { return string.IsNullOrEmpty(save) ? null : Path.Combine(save, LegacyRootName); }

        /// <summary>The file to read for this save: the Storage/Tidewright/ path; else the old world-root's; else the old plugin-folder's; null if none exists.</summary>
        internal static string ToRead(string save, string pluginFolder, out bool legacy)
        {
            legacy = false;
            string w = InWorld(save); if (w != null && File.Exists(w)) return w;
            string wr = LegacyWorldRoot(save); if (wr != null && File.Exists(wr)) { legacy = true; return wr; }
            string l = Legacy(save, pluginFolder); if (l != null && File.Exists(l)) { legacy = true; return l; }
            return null;
        }

        /// <summary>An old world's water: copy it into Storage/Tidewright/ (once; an existing file there is kept). Returns the new path or null.</summary>
        internal static string Migrate(string legacyFile, string save)
        {
            string w = InWorld(save); if (w == null || legacyFile == null || !File.Exists(legacyFile)) return null;
            if (File.Exists(w)) return w;
            string tmp = w + ".writing";
            File.Copy(legacyFile, tmp, true);
            File.Move(tmp, w);
            return w;
        }
    }

    internal sealed class Saved
    {
        internal const int Magic = 0x44594848;   // "HHYD"
        internal const int StreamMagic = 0x4D525453;   // "STRM" (2026-11-11)
        internal const int Format = 2;                // 2 (2026-10-21): + the ice; 1 still read
        public long PlanetId;
        public Vector3D Anchor;
        public int N; public double Dx;
        public long Poured, Drained;
        public long[] D; public float[] U, V;
        public float[] Ice;                         // m per column (null: none; format 1)
        public List<Source> Sources = new List<Source>();
        public string Note = "";

        internal static Saved From(Region r, List<Source> sources)
        {
            var b = r.Basin;
            var s = new Saved { PlanetId = r.PlanetId, Anchor = r.Origin, N = r.N, Dx = r.Dx, Poured = b.Poured, Drained = b.Drained, D = (long[])b.D.Clone(), U = (float[])b.U.Clone(), V = (float[])b.V.Clone() };
            foreach (var src in sources) s.Sources.Add(src);
            var f = IceDriver.Field; if (f != null && ReferenceEquals(IceDriver.For, r) && f.H.Length == r.N * r.N) s.Ice = (float[])f.H.Clone();
            return s;
        }

        internal void Write(Stream outer)
        {
            using (var z = new GZipStream(outer, CompressionLevel.Fastest, true))
            using (var w = new BinaryWriter(z))
            {
                w.Write(Magic); w.Write(Format); w.Write(Note ?? "");
                w.Write(PlanetId); w.Write(Anchor.X); w.Write(Anchor.Y); w.Write(Anchor.Z);
                w.Write(N); w.Write(Dx); w.Write(Poured); w.Write(Drained);
                // Whole arrays at once (0.3.2: a 1 km region is a million columns). The bytes are the same as
                // writing each value (little-endian), so files of 0.2.x read back unchanged.
                WriteBlock(w, D, D.Length * 8); WriteBlock(w, U, U.Length * 4); WriteBlock(w, V, V.Length * 4);
                w.Write(Sources.Count);
                foreach (var s in Sources)
                {
                    w.Write(s.Id); w.Write(s.Kind ?? ""); w.Write(s.I); w.Write(s.J); w.Write(s.Radius); w.Write(s.Rate);
                    w.Write(s.Target); w.Write(s.Remaining); w.Write(s.Delivered);
                }
                w.Write(Ice != null);
                if (Ice != null) WriteBlock(w, Ice, Ice.Length * 4);
                // 2026-11-11 the streams' lines and water (Stream1D), before the end mark: a file without it ends at Magic and reads as before
                foreach (var st in Sources) if (st.Kind == "hyd streams" && st.Line != null)
                {
                    w.Write(StreamMagic); w.Write(st.Id); w.Write(st.Line.Length); foreach (var v in st.Line) w.Write(v);
                    var vol = st.Net != null ? st.Net.Vol : new double[0]; w.Write(vol.Length); foreach (var v in vol) w.Write(v);
                }
                w.Write(Magic);   // the end, so a cut-off file is refused rather than half read
            }
        }

        internal static Saved Read(Stream outer, out string err)
        {
            err = null;
            using (var z = new GZipStream(outer, CompressionMode.Decompress, true))
            using (var r = new BinaryReader(z))
            {
                if (r.ReadInt32() != Magic) { err = "not a Hopeless Hydro water file"; return null; }
                int fmt = r.ReadInt32();
                if (fmt != 1 && fmt != Format) { err = "water file format " + fmt + ", this build reads 1 to " + Format; return null; }
                var s = new Saved { Note = r.ReadString() };
                s.PlanetId = r.ReadInt64(); s.Anchor = new Vector3D(r.ReadDouble(), r.ReadDouble(), r.ReadDouble());
                s.N = r.ReadInt32(); s.Dx = r.ReadDouble(); s.Poured = r.ReadInt64(); s.Drained = r.ReadInt64();
                if (s.N <= 0 || s.N > 4096) { err = "bad size " + s.N; return null; }
                int c = s.N * s.N;
                s.D = new long[c]; s.U = new float[c]; s.V = new float[c];
                ReadBlock(r, s.D, c * 8); ReadBlock(r, s.U, c * 4); ReadBlock(r, s.V, c * 4);
                int ns = r.ReadInt32();
                for (int k = 0; k < ns; k++)
                {
                    var src = new Source { Id = r.ReadInt32(), Kind = r.ReadString(), I = r.ReadDouble(), J = r.ReadDouble(), Radius = r.ReadDouble(), Rate = r.ReadDouble(), Target = r.ReadDouble(), Remaining = r.ReadDouble(), Delivered = r.ReadDouble() };
                    s.Sources.Add(src);
                }
                if (fmt >= 2 && r.ReadBoolean()) { s.Ice = new float[c]; ReadBlock(r, s.Ice, c * 4); }
                int mark = r.ReadInt32();
                while (mark == StreamMagic)
                {
                    int id = r.ReadInt32(), nl = r.ReadInt32(); var line = new double[nl]; for (int q = 0; q < nl; q++) line[q] = r.ReadDouble();
                    int nv = r.ReadInt32(); var vol = new double[nv]; for (int q = 0; q < nv; q++) vol[q] = r.ReadDouble();
                    foreach (var src in s.Sources) if (src.Id == id) { src.Line = line; src.SavedVol = vol; }
                    mark = r.ReadInt32();
                }
                if (mark != Magic) { err = "the water file does not end where this build expects (cut short, or written by a different layout)"; return null; }
                return s;
            }
        }

        static void WriteBlock(BinaryWriter w, Array a, int bytes)
        {
            var buf = new byte[Math.Min(bytes, 1 << 20)];
            for (int off = 0; off < bytes; off += buf.Length)
            {
                int n = Math.Min(buf.Length, bytes - off);
                Buffer.BlockCopy(a, off, buf, 0, n); w.Write(buf, 0, n);
            }
        }

        static void ReadBlock(BinaryReader r, Array a, int bytes)
        {
            var buf = new byte[Math.Min(bytes, 1 << 20)];
            for (int off = 0; off < bytes; off += buf.Length)
            {
                int n = Math.Min(buf.Length, bytes - off), got = 0;
                while (got < n) { int k = r.Read(buf, got, n - got); if (k <= 0) throw new EndOfStreamException("the water file is cut short"); got += k; }
                Buffer.BlockCopy(buf, 0, a, off, n);
            }
        }

        /// <summary>Put the saved water into a region built on the same anchor (its ledger included).</summary>
        internal string Into(Region reg)
        {
            var b = reg.Basin;
            if (reg.N != N || Math.Abs(reg.Dx - Dx) > 1e-9) return "the saved square is " + N + " x " + N + " of " + Dx + " m, this build's is " + reg.N + " x " + reg.N + " of " + reg.Dx + " m";
            Array.Copy(D, b.D, D.Length); Array.Copy(U, b.U, U.Length); Array.Copy(V, b.V, V.Length);
            b.Poured = Poured; b.Drained = Drained;
            b.Rescan();                                     // written wholesale: the next step looks at every column
            IceDriver.Pending = Ice;                        // 2026-10-21: the ice it had, laid when the region's ice begins
            return b.LedgerError();
        }

        internal long Held { get { long h = 0; foreach (var d in D) h += d; return h; } }
    }
}

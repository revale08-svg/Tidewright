// THE MESHER: naive surface nets over the water field.
//
// One vertex per cell whose eight corners straddle zero, placed at the mean of the edge crossings;
// one quad per sign-changing sample edge, joining the four cells around it. No case tables, so there
// is nothing to mistype, and the result is closed wherever the field is.
//
// Chunked so each piece fits a runtime model: Render11 converts runtime-model indices to UInt16
// (read from VRage.Render11: conv.u2 in the AddRuntimeModel handler), so a chunk must stay under
// 65,536 vertices. A chunk OWNS the sample edges whose base sample lies in [c0, c1); the cells around
// an owned edge may lie one cell outside the chunk, and those vertices are computed again by the
// neighbour from the same field, so seams match exactly with no shared state between chunks.
//
// Positions come out relative to the chunk's base sample c0, in metres (1 sample = 1 m). Runtime
// models store positions as HALF floats (MyVertexFormatPositionH4), so keeping them chunk-local --
// within ~33 m of zero -- holds them to about 1.6 cm; planet-scale coordinates would not survive.
using System;
using System.Collections.Generic;
using VRageMath;

namespace HopelessWater
{
    public sealed class MeshData
    {
        public readonly List<Vector3> Positions = new List<Vector3>();
        public readonly List<Vector3> Normals = new List<Vector3>();
        public readonly List<Vector3> Tangents = new List<Vector3>();
        public readonly List<Vector2> UV = new List<Vector2>();
        public readonly List<int> Indices = new List<int>();
        public BoundingBox Box = BoundingBox.CreateInvalid();
        public Vector3I Base;
        public int Quads;
        public bool Overflow;
    }

    public static class SurfaceNets
    {
        public const int MaxVertices = 65535;

        /// <summary>Mesh the part of the field owned by [c0, c1).</summary>
        /// <param name="g">Field, x fastest, nx*ny*nz samples. Positive is inside.</param>
        /// <param name="e1">Unit tangent direction for texture U (and the vertex tangent).</param>
        /// <param name="e2">Unit tangent direction for texture V.</param>
        /// <param name="uvScale">Texture repeats per metre.</param>
        /// <param name="uvOrigin">Field-space point where UV is zero, so all chunks agree.</param>
        public static MeshData Chunk(int nx, int ny, int nz, float[] g, Vector3I c0, Vector3I c1,
                                     Vector3 e1, Vector3 e2, float uvScale, Vector3 uvOrigin)
        {
            var m = new MeshData { Base = c0 };
            // Cells that may be needed: [c0 - 1, c1), clipped to valid cells [0, n - 2].
            Vector3I lo = Vector3I.Max(c0 - Vector3I.One, Vector3I.Zero);
            Vector3I hi = Vector3I.Min(c1, new Vector3I(nx - 1, ny - 1, nz - 1)); // exclusive
            int sx = hi.X - lo.X, sy = hi.Y - lo.Y, sz = hi.Z - lo.Z;
            if (sx <= 0 || sy <= 0 || sz <= 0) return m;
            var vid = new int[sx * sy * sz];
            for (int i = 0; i < vid.Length; i++) vid[i] = -2; // -2 unknown, -1 none

            Func<int, int, int, int> cellVertex = null;
            cellVertex = (x, y, z) =>
            {
                if (x < lo.X || y < lo.Y || z < lo.Z || x >= hi.X || y >= hi.Y || z >= hi.Z) return -1;
                int k = (x - lo.X) + sx * ((y - lo.Y) + sy * (z - lo.Z));
                if (vid[k] != -2) return vid[k];
                vid[k] = MakeVertex(m, nx, ny, g, x, y, z, c0, e1, e2, uvScale, uvOrigin);
                return vid[k];
            };

            int xa = Math.Max(c0.X, 0), ya = Math.Max(c0.Y, 0), za = Math.Max(c0.Z, 0);
            int xb = Math.Min(c1.X, nx), yb = Math.Min(c1.Y, ny), zb = Math.Min(c1.Z, nz);
            for (int z = za; z < zb; z++)
            for (int y = ya; y < yb; y++)
            for (int x = xa; x < xb; x++)
            {
                float g0 = g[x + nx * (y + ny * z)];
                bool in0 = g0 > 0f;
                // Edge along X: (x,y,z)-(x+1,y,z); cells around it differ in y and z.
                if (x + 1 < nx && in0 != (g[(x + 1) + nx * (y + ny * z)] > 0f))
                    Quad(m, in0, cellVertex(x, y - 1, z - 1), cellVertex(x, y, z - 1), cellVertex(x, y, z), cellVertex(x, y - 1, z));
                // Edge along Y: cells differ in z and x (cyclic order keeps every quad wound the same way).
                if (y + 1 < ny && in0 != (g[x + nx * ((y + 1) + ny * z)] > 0f))
                    Quad(m, in0, cellVertex(x - 1, y, z - 1), cellVertex(x - 1, y, z), cellVertex(x, y, z), cellVertex(x, y, z - 1));
                // Edge along Z: cells differ in x and y.
                if (z + 1 < nz && in0 != (g[x + nx * (y + ny * (z + 1))] > 0f))
                    Quad(m, in0, cellVertex(x - 1, y - 1, z), cellVertex(x, y - 1, z), cellVertex(x, y, z), cellVertex(x - 1, y, z));
                if (m.Positions.Count > MaxVertices) { m.Overflow = true; return m; }
            }
            return m;
        }

        static void Quad(MeshData m, bool inside0, int a, int b, int c, int d)
        {
            if (a < 0 || b < 0 || c < 0 || d < 0) return; // at the field's edge: no cell on one side
            m.Quads++;
            // Water at the edge's base sample: the face looks toward +axis. Otherwise flip.
            if (inside0) { m.Indices.Add(a); m.Indices.Add(b); m.Indices.Add(c); m.Indices.Add(a); m.Indices.Add(c); m.Indices.Add(d); }
            else { m.Indices.Add(a); m.Indices.Add(c); m.Indices.Add(b); m.Indices.Add(a); m.Indices.Add(d); m.Indices.Add(c); }
        }

        static readonly int[,] Corner =
        {
            {0,0,0},{1,0,0},{0,1,0},{1,1,0},{0,0,1},{1,0,1},{0,1,1},{1,1,1}
        };
        static readonly int[,] Edge =
        {
            {0,1},{2,3},{4,5},{6,7}, {0,2},{1,3},{4,6},{5,7}, {0,4},{1,5},{2,6},{3,7}
        };

        static int MakeVertex(MeshData m, int nx, int ny, float[] g, int x, int y, int z, Vector3I c0,
                              Vector3 e1, Vector3 e2, float uvScale, Vector3 uvOrigin)
        {
            var c = new float[8];
            bool any = false, all = true;
            for (int k = 0; k < 8; k++)
            {
                c[k] = g[(x + Corner[k, 0]) + nx * ((y + Corner[k, 1]) + ny * (z + Corner[k, 2]))];
                bool inside = c[k] > 0f;
                any |= inside; all &= inside;
            }
            if (!any || all) return -1;

            Vector3 sum = Vector3.Zero; int cross = 0;
            for (int e = 0; e < 12; e++)
            {
                int a = Edge[e, 0], b = Edge[e, 1];
                if ((c[a] > 0f) == (c[b] > 0f)) continue;
                float t = c[a] / (c[a] - c[b]);
                sum += new Vector3(Corner[a, 0] + t * (Corner[b, 0] - Corner[a, 0]),
                                   Corner[a, 1] + t * (Corner[b, 1] - Corner[a, 1]),
                                   Corner[a, 2] + t * (Corner[b, 2] - Corner[a, 2]));
                cross++;
            }
            Vector3 l = sum / cross; // cell-local, in [0,1]^3

            // Gradient of the trilinear interpolant at l; the normal points out of the water.
            float u = l.X, v = l.Y, w = l.Z;
            float gx = 0, gy = 0, gz = 0;
            for (int k = 0; k < 8; k++)
            {
                float fx = Corner[k, 0] == 1 ? u : 1 - u, fy = Corner[k, 1] == 1 ? v : 1 - v, fz = Corner[k, 2] == 1 ? w : 1 - w;
                float sx = Corner[k, 0] == 1 ? 1 : -1, sy = Corner[k, 1] == 1 ? 1 : -1, sz = Corner[k, 2] == 1 ? 1 : -1;
                gx += c[k] * sx * fy * fz; gy += c[k] * fx * sy * fz; gz += c[k] * fx * fy * sz;
            }
            var n = new Vector3(-gx, -gy, -gz);
            float len = n.Length();
            n = len > 1e-6f ? n / len : Vector3.Cross(e1, e2);

            var pField = new Vector3(x, y, z) + l;           // field space
            var p = pField - new Vector3(c0.X, c0.Y, c0.Z);  // chunk-local
            var t3 = e1 - n * Vector3.Dot(e1, n);
            float tl = t3.Length();
            t3 = tl > 1e-6f ? t3 / tl : Vector3.Normalize(Vector3.Cross(n, e2));
            var rel = pField - uvOrigin;

            int id = m.Positions.Count;
            m.Positions.Add(p);
            m.Normals.Add(n);
            m.Tangents.Add(t3);
            m.UV.Add(new Vector2(Vector3.Dot(rel, e1) * uvScale, Vector3.Dot(rel, e2) * uvScale));
            m.Box.Include(p);
            return id;
        }
    }
}

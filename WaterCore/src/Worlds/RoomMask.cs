// HOPELESS WORLDS SHARED SOURCE (Hydro's src/worlds is the master; sync-worlds.sh pushes it to Water).
// The sealed room's air box for the water shader: packed into four floats so the sea seen through a window stays outside the glass.
using System;
using VRageMath;

namespace HopelessWorlds
{
	internal static class RoomMask
	{
		internal const float WashMarker = -7.2f;

		internal const float MoteMarker = -6.22f;

		private const float Pad = 0.03f;

		private static bool _proved;

		private static bool _packOk = true;

		internal static void Frame(Vector3D up, Vector3D gridRight, out double yaw, out Vector3D right, out Vector3D forward)
		{
			Vector3D vector = ((!(Math.Abs(up.Z) < 0.9)) ? new Vector3D(1.0, 0.0, 0.0) : new Vector3D(0.0, 0.0, 1.0));
			Vector3D vector3D = Vector3D.Cross(up, vector);
			double num = vector3D.Length();
			if (num < 1E-08)
			{
				vector3D = new Vector3D(1.0, 0.0, 0.0);
			}
			else
			{
				vector3D /= num;
			}
			Vector3D vector3D2 = Vector3D.Cross(vector3D, up);
			double num2 = vector3D2.Length();
			if (num2 > 1E-08)
			{
				vector3D2 /= num2;
			}
			Vector3D vector2 = gridRight - up * Vector3D.Dot(gridRight, up);
			double num3 = vector2.Length();
			if (num3 < 1E-08)
			{
				yaw = 0.0;
			}
			else
			{
				vector2 /= num3;
				yaw = Math.Atan2(Vector3D.Dot(vector2, vector3D2), Vector3D.Dot(vector2, vector3D));
			}
			double num4 = Math.Cos(yaw);
			double num5 = Math.Sin(yaw);
			right = vector3D * num4 + vector3D2 * num5;
			forward = Vector3D.Cross(up, right);
			double num6 = forward.Length();
			if (num6 > 1E-08)
			{
				forward /= num6;
			}
		}

		internal static bool Pack(Vector3 relMin, Vector3 relMax, double yaw, double depth, out float p0, out float p1, out float p2, out float p3)
		{
			p0 = (p1 = (p2 = (p3 = 0f)));
			relMin.X -= 0.03f;
			relMin.Y -= 0.03f;
			relMin.Z -= 0.03f;
			relMax.X += 0.03f;
			relMax.Y += 0.03f;
			relMax.Z += 0.03f;
			bool flag = !Fits(relMin, relMax, 0.01);
			double scale = ((!flag) ? 0.01 : 0.05);
			int minX;
			int minY;
			int minZ;
			int maxX;
			int maxY;
			int maxZ;
			if (!Quant(relMin, relMax, scale, out minX, out minY, out minZ, out maxX, out maxY, out maxZ))
			{
				return false;
			}
			double num = (yaw + Math.PI) / (Math.PI * 2.0);
			num -= Math.Floor(num);
			int num2 = (int)Math.Round(num * 1023.0);
			if (num2 < 0)
			{
				num2 = 0;
			}
			if (num2 > 1023)
			{
				num2 = 1023;
			}
			int num3 = (int)Math.Round(Math.Min(511.0, Math.Max(0.0, depth)));
			uint[] array = new uint[4];
			int at = 0;
			Put(array, ref at, flag ? 1 : 0, 1);
			Put(array, ref at, minX, 12);
			Put(array, ref at, minY, 12);
			Put(array, ref at, minZ, 12);
			Put(array, ref at, maxX, 12);
			Put(array, ref at, maxY, 12);
			Put(array, ref at, maxZ, 12);
			Put(array, ref at, num2, 10);
			Put(array, ref at, num3, 9);
			if (at != 92)
			{
				return false;
			}
			p0 = array[0];
			p1 = array[1];
			p2 = array[2];
			p3 = array[3];
			return Prove(p0, p1, p2, p3, scale, minX, minY, minZ, maxX, maxY, maxZ, num2, num3);
		}

		private static bool Fits(Vector3 a, Vector3 b, double scale)
		{
			return Fit(a.X, scale) && Fit(a.Y, scale) && Fit(a.Z, scale) && Fit(b.X, scale) && Fit(b.Y, scale) && Fit(b.Z, scale);
		}

		private static bool Fit(double v, double scale)
		{
			double num = v / scale;
			return num >= -2048.0 && num <= 2047.0;
		}

		private static bool Quant(Vector3 a, Vector3 b, double scale, out int minX, out int minY, out int minZ, out int maxX, out int maxY, out int maxZ)
		{
			minX = Low(a.X, scale);
			minY = Low(a.Y, scale);
			minZ = Low(a.Z, scale);
			maxX = High(b.X, scale);
			maxY = High(b.Y, scale);
			maxZ = High(b.Z, scale);
			return minX < maxX && minY < maxY && minZ < maxZ;
		}

		private static int Low(double v, double scale)
		{
			int num = (int)Math.Floor(v / scale);
			if (num < -2048)
			{
				num = -2048;
			}
			if (num > 2047)
			{
				num = 2047;
			}
			return num;
		}

		private static int High(double v, double scale)
		{
			int num = (int)Math.Ceiling(v / scale);
			if (num < -2048)
			{
				num = -2048;
			}
			if (num > 2047)
			{
				num = 2047;
			}
			return num;
		}

		private static void Put(uint[] w, ref int at, int value, int n)
		{
			int num = (1 << n) - 1;
			int num2 = value & num;
			for (int i = 0; i < n; i++)
			{
				int num3 = at / 23;
				int num4 = at - num3 * 23;
				if (((num2 >> i) & 1) != 0)
				{
					w[num3] |= (uint)(1 << num4);
				}
				at++;
			}
		}

		private static int Take(uint[] w, ref int at, int n)
		{
			int num = 0;
			for (int i = 0; i < n; i++)
			{
				int num2 = at / 23;
				int num3 = at - num2 * 23;
				if (((w[num2] >> num3) & 1) != 0)
				{
					num |= 1 << i;
				}
				at++;
			}
			return num;
		}

		private static int Sign12(int u)
		{
			u &= 0xFFF;
			if (u >= 2048)
			{
				u -= 4096;
			}
			return u;
		}

		private static bool Prove(float p0, float p1, float p2, float p3, double scale, int minX, int minY, int minZ, int maxX, int maxY, int maxZ, int qy, int qd)
		{
			if (_proved)
			{
				return _packOk;
			}
			_proved = true;
			uint[] w = new uint[4]
			{
				(uint)p0,
				(uint)p1,
				(uint)p2,
				(uint)p3
			};
			int at = 0;
			int num = Take(w, ref at, 1);
			int num2 = Sign12(Take(w, ref at, 12));
			int num3 = Sign12(Take(w, ref at, 12));
			int num4 = Sign12(Take(w, ref at, 12));
			int num5 = Sign12(Take(w, ref at, 12));
			int num6 = Sign12(Take(w, ref at, 12));
			int num7 = Sign12(Take(w, ref at, 12));
			int num8 = Take(w, ref at, 10);
			int num9 = Take(w, ref at, 9);
			_packOk = at == 92 && num == ((scale > 0.02) ? 1 : 0) && num2 == minX && num3 == minY && num4 == minZ && num5 == maxX && num6 == maxY && num7 == maxZ && num8 == qy && num9 == qd;
			WLog.Line((!_packOk) ? "room window: the glass mask did not read back -- the outside view stays dry" : "room window: the glass mask packs and reads back");
			return _packOk;
		}
	}
}


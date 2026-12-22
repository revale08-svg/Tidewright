// HOPELESS WORLDS SHARED SOURCE (Hydro's src/worlds is the master; sync-worlds.sh pushes it to Water).
// A breach in a pressurised grid under water throws bubbles with the game's air leak (a patch on MyGridGasSystem.AddDepressurizationEffects).
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using Sandbox.Game.Multiplayer;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace HopelessWorlds
{
	internal static class LeakBubbles
	{
		internal delegate bool Under(Vector3D at, out Vector3D up);

		private const string Key = "HopelessWorlds.LeakBubbles/3";

		private const string MatName = "HopelessWorlds_LeakBubble";

		private const int MaxGush = 4;

		private const int GushStride = 15;

		private const int MaxBubble = 640;

		private const int BubbleStride = 9;

		private const double GushSeconds = 2.2;

		private const int SpawnPerFrame = 48;

		internal static bool Patched;

		private static bool _noted;

		private static string _fault;

		internal static void Listen(Under probe)
		{
			if (probe != null)
			{
				Probes().Add(probe);
			}
		}

		internal static void TryInit(Harmony harmony)
		{
			if (Patched || harmony == null)
			{
				return;
			}
			try
			{
				MethodInfo methodInfo = AccessTools.Method(typeof(MyGridGasSystem), "AddDepressurizationEffects");
				if (methodInfo == null)
				{
					WLog.Line("leak bubbles: AddDepressurizationEffects was not found");
					return;
				}
				MethodInfo original = methodInfo;
				HarmonyMethod postfix = new HarmonyMethod(typeof(LeakBubbles).GetMethod("After", BindingFlags.Public | BindingFlags.Static));
				harmony.Patch(original, null, postfix);
				Patched = true;
				WLog.Line("leak bubbles: a breach under water throws the jetpack's bubbles with the air leak");
			}
			catch (Exception ex)
			{
				WLog.Line("leak bubbles: patch failed -- " + ex.Message);
			}
		}

		public static void After(MyCubeGrid grid, Vector3I from, Vector3I to)
		{
			try
			{
				if (Sync.IsDedicated || grid == null || grid.MarkedForClose || from == to)
				{
					return;
				}
				Vector3D vector3D = grid.GridIntegerToWorld(from);
				Vector3D value = grid.GridIntegerToWorld(to) - vector3D;
				if (value.LengthSquared() < 1E-06)
				{
					return;
				}
				value = Vector3D.Normalize(value);
				Vector3D vector3D2 = -value;
				Vector3D vector3D3 = vector3D;
				MySlimBlock cubeBlock = grid.GetCubeBlock(from);
				if (cubeBlock != null)
				{
					vector3D3 = cubeBlock.WorldPosition;
					if (cubeBlock.BlockDefinition != null && cubeBlock.BlockDefinition.DepressurizationEffectOffset.HasValue && cubeBlock.FatBlock != null)
					{
						vector3D3 = Vector3D.Transform(cubeBlock.BlockDefinition.DepressurizationEffectOffset.Value, cubeBlock.FatBlock.PositionComp.WorldMatrixRef);
					}
				}
				Vector3D vector3D4 = vector3D3 + vector3D2 * ((double)grid.GridSize * 0.65);
				Vector3D up;
				if (Submerged(vector3D4, out up) || Submerged(vector3D3, out up))
				{
					Vector3D ship = Vector3D.Zero;
					if (grid.Physics != null)
					{
						ship = grid.Physics.LinearVelocity;
					}
					float scale = ((!(grid.GridSize < 1f)) ? 1f : 0.4f);
					Note(vector3D4, vector3D2, up, ship, scale);
				}
			}
			catch (Exception ex)
			{
				if (_fault == null)
				{
					_fault = ex.Message;
					WLog.Line("leak bubbles: the breach threw -- " + ex.Message);
				}
			}
		}

		internal static void Draw()
		{
			if (_fault != null)
			{
				return;
			}
			try
			{
				if (MyAPIGateway.Session == null || MyAPIGateway.Session.Camera == null)
				{
					return;
				}
				MyStringId orCompute = MyStringId.GetOrCompute("HopelessWorlds_LeakBubble");
				RenderHook.RequestTransparent("HopelessWorlds_LeakBubble", Make);
				if (!RenderHook.TransparentReady("HopelessWorlds_LeakBubble"))
				{
					return;
				}
				object[] array = Box();
				double totalSeconds = MyAPIGateway.Session.ElapsedPlayTime.TotalSeconds;
				double num = (double)array[3];
				if (num == totalSeconds)
				{
					return;
				}
				double num2 = totalSeconds - num;
				if (num2 < 0.0 || num2 > 0.1)
				{
					num2 = 0.016;
				}
				array[3] = totalSeconds;
				Step(array, totalSeconds, num2);
				Vector3D position = MyAPIGateway.Session.Camera.Position;
				double[] array2 = (double[])array[2];
				for (int i = 0; i < 640; i++)
				{
					int num3 = i * 9;
					if (!(array2[num3 + 6] <= 0.0))
					{
						Vector3D vector3D = new Vector3D(array2[num3], array2[num3 + 1], array2[num3 + 2]);
						if (!(Vector3D.DistanceSquared(vector3D, position) > 19600.0))
						{
							float num4 = ((!(array2[num3 + 6] < 0.8)) ? 1f : ((float)(array2[num3 + 6] / 0.8)));
							Vector4 color = new Vector4(1f, 1f, 1f, 0.55f * num4);
							MyTransparentGeometry.AddPointBillboard(orCompute, color, vector3D, (float)array2[num3 + 7], 0f);
						}
					}
				}
			}
			catch (Exception ex)
			{
				if (_fault == null)
				{
					_fault = ex.Message;
					WLog.Line("leak bubbles: drawing threw (off for this run) -- " + ex.Message);
				}
			}
		}

		private static void Note(Vector3D pos, Vector3D dir, Vector3D up, Vector3D ship, float scale)
		{
			object[] array = Box();
			double num = ((MyAPIGateway.Session == null) ? 0.0 : MyAPIGateway.Session.ElapsedPlayTime.TotalSeconds);
			double[] array2 = (double[])array[1];
			int num2 = -1;
			double num3 = double.MaxValue;
			int num4 = 0;
			for (int i = 0; i < 4; i++)
			{
				int num5 = i * 15;
				double num6 = array2[num5 + 6];
				if (num6 > 0.0 && num < array2[num5 + 7])
				{
					Vector3D value = new Vector3D(array2[num5], array2[num5 + 1], array2[num5 + 2]);
					if (Vector3D.DistanceSquared(value, pos) < 0.25 && num - num6 < 0.35)
					{
						return;
					}
				}
				else if (num2 < 0)
				{
					num2 = i;
				}
				if (num6 < num3)
				{
					num3 = num6;
					num4 = i;
				}
			}
			if (num2 < 0)
			{
				num2 = num4;
			}
			int num7 = num2 * 15;
			array2[num7] = pos.X;
			array2[num7 + 1] = pos.Y;
			array2[num7 + 2] = pos.Z;
			array2[num7 + 3] = dir.X;
			array2[num7 + 4] = dir.Y;
			array2[num7 + 5] = dir.Z;
			array2[num7 + 6] = num;
			array2[num7 + 7] = num + 2.2;
			array2[num7 + 8] = up.X;
			array2[num7 + 9] = up.Y;
			array2[num7 + 10] = up.Z;
			array2[num7 + 11] = scale;
			array2[num7 + 12] = ship.X;
			array2[num7 + 13] = ship.Y;
			array2[num7 + 14] = ship.Z;
			if (!_noted)
			{
				_noted = true;
				WLog.Line("leak bubbles: the hole is under water, the stream is on");
			}
		}

		private static void Step(object[] box, double time, double dt)
		{
			double[] array = (double[])box[1];
			double[] array2 = (double[])box[2];
			int num = (int)box[4];
			for (int i = 0; i < 640; i++)
			{
				int num2 = i * 9;
				if (!(array2[num2 + 6] <= 0.0))
				{
					array2[num2] += array2[num2 + 3] * dt;
					array2[num2 + 1] += array2[num2 + 4] * dt;
					array2[num2 + 2] += array2[num2 + 5] * dt;
					array2[num2 + 6] -= dt;
				}
			}
			for (int j = 0; j < 4; j++)
			{
				int num3 = j * 15;
				if (!(array[num3 + 6] > 0.0) || time >= array[num3 + 7])
				{
					continue;
				}
				Vector3D vector3D = new Vector3D(array[num3], array[num3 + 1], array[num3 + 2]);
				Vector3D vector3D2 = new Vector3D(array[num3 + 3], array[num3 + 4], array[num3 + 5]);
				Vector3D vector3D3 = new Vector3D(array[num3 + 8], array[num3 + 9], array[num3 + 10]);
				float num4 = (float)array[num3 + 11];
				Vector3D vector3D4 = new Vector3D(array[num3 + 12], array[num3 + 13], array[num3 + 14]);
				Vector3D value = Vector3D.CalculatePerpendicularVector(vector3D2);
				if (value.LengthSquared() < 1E-08)
				{
					value = Vector3D.CalculatePerpendicularVector(vector3D3);
				}
				value = Vector3D.Normalize(value);
				Vector3D vector3D5 = Vector3D.Cross(vector3D2, value);
				int num5 = 0;
				for (int k = 0; k < 640; k++)
				{
					if (num5 >= 48)
					{
						break;
					}
					int num6 = k * 9;
					if (!(array2[num6 + 6] > 0.0))
					{
						double num7 = Hash(num) * 6.2831853;
						double num8 = (2.8 + Hash(num + 7) * 2.2) * (0.85 + 0.15 * (double)num4);
						double num9 = 0.35 + Hash(num + 11) * 0.55;
						double num10 = Hash(num + 3) * 0.45;
						Vector3D vector3D6 = vector3D2 * num8 + (value * Math.Cos(num7) + vector3D5 * Math.Sin(num7)) * (num8 * num10) + vector3D3 * num9;
						double num11 = 1.4 + Hash(num + 13) * 1.0;
						Vector3D vector3D7 = vector3D + (value * Math.Cos(num7) + vector3D5 * Math.Sin(num7)) * (Hash(num + 17) * 0.35 * (double)num4);
						array2[num6] = vector3D7.X;
						array2[num6 + 1] = vector3D7.Y;
						array2[num6 + 2] = vector3D7.Z;
						array2[num6 + 3] = vector3D6.X + vector3D4.X;
						array2[num6 + 4] = vector3D6.Y + vector3D4.Y;
						array2[num6 + 5] = vector3D6.Z + vector3D4.Z;
						array2[num6 + 6] = num11;
						array2[num6 + 7] = 0.025 + Hash(num + 19) * 0.025;
						array2[num6 + 8] = num11;
						num += 23;
						num5++;
					}
				}
			}
			box[4] = num;
		}

		private static bool Submerged(Vector3D at, out Vector3D up)
		{
			up = Vector3D.Up;
			List<Delegate> list = Probes();
			for (int i = 0; i < list.Count; i++)
			{
				object[] array = new object[2] { at, up };
				object obj = list[i].DynamicInvoke(array);
				if (obj is bool && (bool)obj)
				{
					if (array[1] is Vector3D)
					{
						up = (Vector3D)array[1];
					}
					if (up.LengthSquared() < 0.25)
					{
						up = Vector3D.Up;
					}
					else
					{
						up = Vector3D.Normalize(up);
					}
					return true;
				}
			}
			return false;
		}

		private static List<Delegate> Probes()
		{
			return (List<Delegate>)Box()[0];
		}

		private static object[] Box()
		{
			object[] array = AppDomain.CurrentDomain.GetData("HopelessWorlds.LeakBubbles/3") as object[];
			if (array != null && array.Length == 5)
			{
				return array;
			}
			array = new object[5]
			{
				new List<Delegate>(),
				new double[60],
				new double[5760],
				0.0,
				0
			};
			AppDomain.CurrentDomain.SetData("HopelessWorlds.LeakBubbles/3", array);
			object[] array2 = AppDomain.CurrentDomain.GetData("HopelessWorlds.LeakBubbles/3") as object[];
			return array2 ?? array;
		}

		private static double Hash(int n)
		{
			uint num = (uint)(n * 1664525 + 1013904223);
			return (double)(num & 0xFFFF) / 65535.0;
		}

		private static MyTransparentMaterial Make()
		{
			MyStringId orCompute = MyStringId.GetOrCompute("HopelessWorlds_LeakBubble");
			MyTransparentMaterial myTransparentMaterial = new MyTransparentMaterial(orCompute, MyTransparentMaterialTextureType.FileTexture, "Textures\\Particles\\Atlas_F_01_ca.dds", "Textures\\Particles\\Atlas_F_01_ca.dds",
				1f, false, false, Vector4.One, Vector4.Zero, new Vector4(0f, 0f, 0f, 2f), new Vector4(0.12f, 0.12f, 0.12f, 0.12f), false, false,
				useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f, alphaSaturation: 1f, reflectivity: 0f, alphaCutout: false, targetSize: null,
				fresnel: 1f, reflectionShadow: 0.1f, gloss: 0.4f, glossTextureAdd: 0.55f, specularColorFactor: 1f);   // names as in Look.cs (the decompile gave them by position)
			myTransparentMaterial.UVOffset = new Vector2(0f, 0.625f);
			myTransparentMaterial.UVSize = new Vector2(1f / 32f, 1f / 32f);
			return myTransparentMaterial;
		}
	}
}


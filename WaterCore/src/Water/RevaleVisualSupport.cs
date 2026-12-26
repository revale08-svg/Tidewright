// Revale visual experiment, 18 October 2026. No simulation update or terrain queries.
// Two additive-bottom triangles reconstruct opaque receivers from the game's depth buffer.
using System;
using System.IO;
using HopelessWater;
using Sandbox.Game.Entities.Character;
using Sandbox.ModAPI;
using Sandbox.Game.World;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace Revale.WaterVisuals
{
    internal static class VisualSupport
    {
        static bool requested, announced;
        static string foamPath, detailPath;
        internal static string FoamTexture { get { return foamPath; } }
        internal static string DetailTexture { get { return detailPath; } }
        static readonly MyStringId FoamMaterial=MyStringId.GetOrCompute("Revale_WaterFroth6");
        internal static void WriteFoam(string folder)
        {
            foamPath=Path.Combine(folder,"Textures","RevaleFoam6.dds");
            Directory.CreateDirectory(Path.GetDirectoryName(foamPath));
            using(var input=PluginAssets.Open("Revale.WaterVisuals.RevaleFoam.dds",PluginAssets.AssetsKey,"RevaleFoam.DDS"))
            {
                if(input==null) throw new InvalidOperationException("Embedded foam texture missing");
                using(var output=File.Create(foamPath)) input.CopyTo(output);
            }
            detailPath=Path.Combine(folder,"Textures","RevaleWaterDetailAtlas.dds");
            using(var input=PluginAssets.Open("Revale.WaterVisuals.RevaleWaterDetailAtlas.dds",PluginAssets.AssetsKey,"RevaleWaterDetailAtlas.DDS"))
            {
                if(input==null) throw new InvalidOperationException("Embedded water detail atlas missing");
                using(var output=File.Create(detailPath)) input.CopyTo(output);
            }
        }
        internal static string Fault;
        static readonly MyStringId Material = MyStringId.GetOrCompute("Revale_WaterReceiverCaustics");

        static float Sign(float x) { return x >= 0 ? 1 : -1; }
        // Octahedral normal, 12 bits per axis: exactly representable as one float.
        // All triangles in a lake get the SAME code; no pixel/triangle frame snapping.
        internal static float PackUp(Vector3 n)
        {
            n /= Math.Abs(n.X) + Math.Abs(n.Y) + Math.Abs(n.Z);
            float x = n.X, y = n.Y;
            if (n.Z < 0) { x = (1 - Math.Abs(n.Y)) * Sign(n.X); y = (1 - Math.Abs(n.X)) * Sign(n.Y); }
            int a = (int)Math.Round((x * .5f + .5f) * 4095);
            int b = (int)Math.Round((y * .5f + .5f) * 4095);
            return a + b * 4096;
        }
        internal static Vector3 UnpackUp(float code)
        {
            int v = (int)code;
            float x = (v % 4096) / 4095f * 2 - 1, y = (v / 4096) / 4095f * 2 - 1;
            Vector3 n = new Vector3(x, y, 1 - Math.Abs(x) - Math.Abs(y));
            float t = Math.Max(-n.Z, 0);
            n.X -= Sign(n.X) * t; n.Y -= Sign(n.Y) * t;
            return Vector3.Normalize(n);
        }

        internal static void DrawCaustics()
        {
            if (Fault != null || !HopelessWorlds.Pixels.Active) return;
            try
            {
                var cam = MyAPIGateway.Session == null ? null : MyAPIGateway.Session.Camera;
                if (cam == null) return;
                Vector3D eye = cam.Position;
                var sample = WaterBody.At(eye);
                // The receiver shader decides from each opaque pixel's actual depth whether
                // sunlight still reaches it. Camera depth alone must not suppress a lit bed.
                if (!sample.Hit || sample.Depth <= .05 || sample.Depth >= 60 || sample.Owner == null || sample.Owner.Sheet == null) return;
                if (sample.Owner.Liquid == HopelessWorlds.Liquids.WaterKind && UnderwaterEnvironmentPass.IsDrawingThisFrame()) return;
                Vector3 up = (Vector3)sample.Up;
                if (Vector3.Dot(up, MySector.DirectionToSunNormalized) <= .08f) return;
                if (!requested)
                {
                    RenderBridge.RequestTransparent(Material.String, MakeMaterial);
                    requested = true;
                }
                if (!RenderBridge.TransparentReady(Material.String)) return;
                var wm = cam.WorldMatrix;
                // Just outside the normal camera near plane. Hardware depth rejects nearer opaque
                // pixels; the shader discards missing/sky/out-of-water receivers as well.
                double plane = Math.Max(.10, cam.NearPlaneDistance * 1.2);
                double hy = plane * Math.Tan(cam.FovWithZoom * .5) * 1.05;
                double aspect = cam.ViewportSize.Y > 0 ? cam.ViewportSize.X / cam.ViewportSize.Y : 16.0 / 9.0;
                Vector3D r = wm.Right * (hy * aspect), u = wm.Up * hy, c = eye + wm.Forward * plane;
                // Stable lake frame for animation; radial up remains separate in Normal0.
                float code = PackUp((Vector3)sample.Owner.Sheet.Grid.Up);
                float bearing=0, phase=0, waveK=0, waveAmp=0;
                var waves=sample.Owner.Waves;
                float carrierBlend=1;
                if (sample.Owner.OldWaves != null)
                {
                    double f=Math.Max(0,Math.Min(1,(WaterBody.Time-sample.Owner.BlendStart)/WaterLake.BlendSeconds));
                    if (f<.5) { waves=sample.Owner.OldWaves;carrierBlend=(float)(1-2*f); }
                    else carrierBlend=(float)(2*f-1);
                }
                if (waves != null)
                {
                    var xy=sample.Owner.Plane(eye);
                    double ph,kx,ky,k,amp;
                    if (waves.CausticCarrier(xy.X,xy.Y,WaterBody.Time,out ph,out kx,out ky,out k,out amp))
                    {
                        var grid=sample.Owner.Sheet.Grid;
                        Vector3 worldDir=(Vector3)(grid.E1*kx+grid.E2*ky);
                        Vector3 t1,t2;SurfaceGpu.Frame(UnpackUp(code),out t1,out t2);
                        bearing=(float)Math.Atan2(Vector3.Dot(worldDir,t2),Vector3.Dot(worldDir,t1));
                        phase=(float)ph; waveK=(float)k;waveAmp=(float)amp*carrierBlend;
                    }
                }
                Tri(c-r-u, c+r-u, c+r+u, up, (float)sample.Depth, code,bearing,phase,waveK,waveAmp);
                Tri(c-r-u, c+r+u, c-r+u, up, (float)sample.Depth, code,bearing,phase,waveK,waveAmp);
                if (!announced) { Log.Line("Revale visuals: underwater receiver caustics submitted (2 additive-bottom triangles, 60 m view range)"); announced = true; }
            }
            catch (Exception ex)
            {
                Fault = ex.Message;
                Log.Line("Revale receiver caustics: OFF for this run -- " + ex);
            }
        }

        internal static bool SpriteReady()
        {
            if (!HopelessWorlds.Pixels.Active) return false;
            if (!requested) { RenderBridge.RequestTransparent(Material.String, MakeMaterial); requested = true; }
            if(foamPath!=null && !RenderBridge.TransparentReady(FoamMaterial.String))
                RenderBridge.RequestTransparent(FoamMaterial.String, MakeFoamMaterial);
            return RenderBridge.TransparentReady(Material.String);
        }

        internal static void Sprite(Vector3D centre, Vector3D right, Vector3D up, Vector4 color, bool shaft, float marker = 0, float pattern = 0, Vector3? normal = null)
        {
            if (!SpriteReady()) return;
            SpriteTri(centre-right-up, centre+right-up, centre+right+up,
                new Vector2(0,0), new Vector2(1,0), new Vector2(1,1), color, shaft, marker, pattern, normal);
            SpriteTri(centre-right-up, centre+right+up, centre-right+up,
                new Vector2(0,0), new Vector2(1,1), new Vector2(0,1), color, shaft, marker, pattern, normal);
        }
        static float SpriteSoft=1f;
        static void SpriteTri(Vector3D a, Vector3D b, Vector3D c, Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector4 color, bool shaft, float marker = 0, float pattern = 0, Vector3? normal = null, float soft = float.NaN)
        {
            MyTriangleBillboard bb;
            MyRenderProxy.TriangleBillboardsPoolWrite.AllocateOrCreate(out bb);
            bb.Position0=a; bb.Position1=b; bb.Position2=c; bb.Position3=a;
            bb.UV0=uv0; bb.UV1=uv1; bb.UV2=uv2; bb.Normal0=normal ?? Vector3.Up;
            bb.Color=color; bb.AlphaCutout=marker != 0 ? marker : (shaft ? -6f : -4f); bb.Reflectivity=pattern;
            bb.BlendType=shaft ? MyBillboard.BlendTypeEnum.AdditiveBottom : MyBillboard.BlendTypeEnum.Standard;
            bb.Material=marker == -3.5f ? FoamMaterial : Material; bb.ColorIntensity=1; bb.CustomViewProjection=-1; bb.ParentID=uint.MaxValue;
            bb.LocalType=MyBillboard.LocalTypeEnum.Custom; bb.SoftParticleDistanceScale=float.IsNaN(soft) ? SpriteSoft : soft;   // 0.10.3: a room's window sprite sets its own   // 2026-10-31: 1, or the particles' water look (UnderParticles.LookCode)
            var cam=MyAPIGateway.Session.Camera;
            bb.DistanceSquared=(float)Vector3D.DistanceSquared((a+b+c)/3,cam.Position);
            MyRenderProxy.AddBillboard(bb);
        }

        sealed class Wake
        {
            internal Vector3D Centre, Right, Forward;
            internal readonly Vector3D[] Vertices=new Vector3D[9];
            internal readonly bool[] Wet=new bool[9];
            internal float Life, Total;
            internal float Pattern;
            internal double NextSample;
        }
        static readonly Wake[] wakes=MakeWakes();
        static Wake[] MakeWakes() { var a=new Wake[12]; for(int i=0;i<a.Length;i++) a[i]=new Wake(); return a; }
        static int wakeSerial;
        static double nextWake;
        static void BirthWake(Vector3D pos, Vector3D up, Vector3D direction, double time)
        {
            if(time<nextWake) return;
            nextWake=time+.18;
            var w=wakes[wakeSerial++%wakes.Length];
            w.Centre=pos; w.Right=Vector3D.Normalize(Vector3D.Cross(up,direction));
            w.Forward=Vector3D.Cross(w.Right,up);w.Pattern=(wakeSerial*73)%251+1;w.Life=w.Total=1.8f;w.NextSample=0;
        }
        static void DrawWakes(double time, double dt, Vector3D eye)
        {
            if(!RenderBridge.TransparentReady(FoamMaterial.String)) return;
            foreach(var w in wakes)
            {
                if(w.Life<=0)continue;
                w.Life-=(float)dt;
                if(Vector3D.DistanceSquared(w.Centre,eye)>1600)continue;
                float age=w.Total-w.Life, radius=.38f+age*.26f;
                if(time>=w.NextSample) {
                    w.NextSample=time+.066;
                    for(int j=0;j<9;j++) {
                        var p=w.Centre+w.Right*((j%3-1)*radius)+w.Forward*((j/3-1)*radius*1.4);
                        var water=WaterBody.At(p);
                        w.Wet[j]=water.Hit && !water.Frozen;
                        w.Vertices[j]=p+water.Up*(water.Depth+.018);
                    }
                }
                var up=Vector3D.Cross(w.Forward,w.Right);
                float light=.18f+1.2f*Math.Max(0,Vector3.Dot((Vector3)up,MySector.DirectionToSunNormalized));
                float fade=Math.Min(1,age/.12f)*Math.Max(0,w.Life/w.Total);
                var color=new Vector4(light,light,light,.88f*fade);
                for(int j=0;j<2;j++)for(int i=0;i<2;i++) {
                    int a=i+j*3,b=a+1,c=a+4,d=a+3;
                    if(!w.Wet[a]||!w.Wet[b]||!w.Wet[c]||!w.Wet[d])continue;
                    if(GridWaterMask.IntersectsFoamPatch(w.Vertices[a],w.Vertices[b],w.Vertices[c],w.Vertices[d])) continue;
                    var ua=new Vector2(i*.5f,j*.5f);var ub=ua+new Vector2(.5f,0);
                    var uc=ua+new Vector2(.5f,.5f);var ud=ua+new Vector2(0,.5f);
                    SpriteTri(w.Vertices[a],w.Vertices[b],w.Vertices[c],ua,ub,uc,color,false,-3.5f,w.Pattern);
                    SpriteTri(w.Vertices[a],w.Vertices[c],w.Vertices[d],ua,uc,ud,color,false,-3.5f,w.Pattern);
                }
            }
        }
        internal static float Immersion=1;
        static double nextUnderwaterFlash, underwaterFlashEnd;
        static float underwaterFlashStrength;
        internal static float UnderwaterBlend(bool hit, double depth)
        {
            if(!hit || depth<=DisplayedSea.UnderwaterEpsilon) return 0;
            float b=(float)Math.Min(1,(depth-DisplayedSea.UnderwaterEpsilon)/.65);
            float density=.38f+.10f*(1-(float)Math.Exp(-Math.Max(0,depth-1)/12));
            return Math.Min(.60f,density*Immersion)*b*b*(3-2*b);
        }
        internal static bool HasRenderedSurface(WaterSample water, bool hydroUnderwater = false, bool untiledSeaActive = false)
        {
            if (!water.Hit) return false;
            if (water.Owner != null && (water.Owner.Sheet != null || water.Owner.Pocket != null)) return true;
            if (water.Ring) return true;
            if (hydroUnderwater && string.Equals(water.Lake, "hydro", StringComparison.OrdinalIgnoreCase)) return true;
            if (water.Owner == null && untiledSeaActive && string.Equals(water.Lake, "sea", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal static bool ShouldTriggerUnderwaterFx(WaterSample water, bool window, bool inExternalAir, bool inDryHull,
            bool hydroUnderwater = false, bool untiledSeaActive = false)
        {
            if (!HasRenderedSurface(water, hydroUnderwater, untiledSeaActive)) return false;
            bool isWaterLiquid = water.Owner == null || water.Owner.Liquid == HopelessWorlds.Liquids.WaterKind;
            if (!isWaterLiquid || inExternalAir) return false;
            return window || (DisplayedSea.Submerged(water.Depth) && !inDryHull);
        }

        static void UnderwaterTint()
        {
            var cam=MyAPIGateway.Session.Camera;var water=DisplayedSea.VisualAt(cam.Position);   // 0.1.3: the depth under the surface the GPU draws (WaterBody.At stays for physics)
            // 0.10.3 (from 0.10.2): from a drained room's air the wash is drawn for the sea outside its windows only (RoomMask: the
            // room's box in four floats, marker -7.2); a room another plugin draws as air gets no wash at all
            bool hydroUnder = HopelessHydro.HydroSession.Underwater;
            bool untiledSea = GpuWater.HasUntiledSea;
            bool rendered = HasRenderedSurface(water, hydroUnder, untiledSea);
            float m0=0,m1=0,m2=0,m3=0;
            bool window=rendered && water.Up.LengthSquared()>.25 && HopelessWorlds.DryRoom.Window(cam.Position,water.Up,water.Depth,out m0,out m1,out m2,out m3);
            bool inExternalAir = HopelessWorlds.DryRoom.AirNow() && !window;
            bool inDryHull = GridWaterMask.Contains(cam.Position);
            bool underFxHit = ShouldTriggerUnderwaterFx(water, window, inExternalAir, inDryHull, hydroUnder, untiledSea);
            UnderwaterEnvironmentPass.PublishSnapshot(cam.Position,water.Up,(float)water.Depth,
                underFxHit,m0,m1,m2,m3,window,water.Owner);
            if (underFxHit && UnderwaterEnvironmentPass.IsDrawingThisFrame()) return;
            if(!rendered || (!window && inDryHull)) return;
            // The legacy wash packs unsigned eye depth and needs the submerged engine fog tag.
            if (window && !DisplayedSea.Submerged(water.Depth)) return;
            float alpha=UnderwaterBlend(water.Hit,water.Depth);
            // Open wash is submerged-only. |Depth|<0.45 used to emit above water and the sprite
            // painted untagged air fog as an opaque black band on the waterline.
            if (!window && water.Depth <= DisplayedSea.UnderwaterEpsilon) return;
            if (!window && water.Depth < 0.15f)
            {
                float t = (float)((water.Depth - DisplayedSea.UnderwaterEpsilon) / (0.15 - DisplayedSea.UnderwaterEpsilon));
                if (t < 0) t = 0; else if (t > 1) t = 1;
                alpha = Math.Max(alpha, 0.06f * t * t * (3f - 2f * t) * Immersion);
            }
            if (alpha <= 0 && !window) return;
            float day=.18f+.82f*Math.Max(0,Vector3.Dot((Vector3)water.Up,MySector.DirectionToSunNormalized));
            double plane=Math.Max(.1,cam.NearPlaneDistance*1.2), half=plane*Math.Tan(cam.FovWithZoom*.5)*1.03;
            double aspect=cam.ViewportSize.X/Math.Max(1,cam.ViewportSize.Y);
            var wm=cam.WorldMatrix;
            var up=water.Up.LengthSquared()>.25 ? Vector3D.Normalize(water.Up) : Vector3D.Zero;
            // Exploration-led palette: luminous turquoise near the surface, blue at diving
            // depth, then a restrained navy in the deep. Smooth transitions keep the waterline
            // and vertical travel free of sudden colour bands; nearby geometry stays readable.
            float middle=Math.Max(0,Math.Min(1,((float)water.Depth-2f)/12f));
            float deep=Math.Max(0,Math.Min(1,((float)water.Depth-20f)/35f));
            var tint=Vector3.Lerp(new Vector3(.012f,.10f,.13f),new Vector3(.008f,.045f,.105f),middle);
            tint=Vector3.Lerp(tint,new Vector3(.003f,.016f,.055f),deep)*day;
            // A bolt above the lake lights the water column as a brief cool,
            // scattered flash. It is synchronized to the game's actual bolt list.
            float flash=HopelessWorlds.LightningLight.Find(cam.Position,WaterBody.Time);   // 0.7.0: the shared copy
            double now=WaterBody.Time;
            if (flash > 0 && now >= nextUnderwaterFlash)
            {
                underwaterFlashStrength=Math.Min(1f,(float)Math.Floor(flash/1048576f)/7f);
                underwaterFlashEnd=now+.16;
                nextUnderwaterFlash=now+35;
            }
            if(now<underwaterFlashEnd)
                tint+=new Vector3(.12f,.18f,.24f)*underwaterFlashStrength*(float)Math.Min(1,(underwaterFlashEnd-now)/.12);
            Vector3D centre=cam.Position+wm.Forward*plane, right=wm.Right*(half*aspect), upS=wm.Up*half;
            if(HopelessWorlds.DryRoom.AirNow() && !window) return;
            if(window)
            {
                float keep=HopelessWorlds.DryRoom.SunKeep; if(keep<.02f || keep>1f) keep=.12f;
                var mc=new Vector4(m0,m1,m2,keep); var z=Vector2.Zero;
                SpriteTri(centre-right-upS,centre+right-upS,centre+right+upS,z,z,z,mc,false,HopelessWorlds.RoomMask.WashMarker,m3,(Vector3)up,1f);
                SpriteTri(centre-right-upS,centre+right+upS,centre-right+upS,z,z,z,mc,false,HopelessWorlds.RoomMask.WashMarker,m3,(Vector3)up,1f);
            }
            else Sprite(centre,right,upS,new Vector4(tint,alpha),false,-7f,(float)Math.Min(10000,water.Depth),(Vector3)up);
        }

        // Suspended particulates (UnderwaterModel): world-anchored soft dots, lit by what is left of the
        // daylight at their own depth. Sprite marker -4.5 selects the round-dot shape (HW_VisualSprite).
        // 2026-10-31: the particulates, and the flecks and the breath, are made on the GPU now (worlds/UnderParticles; BillboardWater.hlsli
        // HW_UnderParticles; owner: "It should only be on the gpu because that is where the shaders live"). Revale's world-anchored field
        // and its rules are kept in the shader; the game thread only sends the one full-screen sprite carrying the frame's constants
        // (it placed and sent ~180 sprites a frame here before). MotesDrawn is now 1 while that sprite is sent.
        internal static int MotesDrawn;
        internal static float MoteGain=1f;         // particulate brightness/opacity; /water motes 0..3
        static void UnderwaterMotes()
        {
            MotesDrawn=0;
            if(Immersion<=0 || !HopelessWorlds.UnderParticles.Any(MoteGain) || !SpriteReady()) { UnderwaterEnvironmentPass.ClearCharacterEffects(); return; }   // 2026-10-31: also for the GPU shafts alone
            var cam=MyAPIGateway.Session.Camera;var water=DisplayedSea.VisualAt(cam.Position);
            // 0.10.3 (from 0.10.2): seen from a drained room's air, the motes and shafts are drawn outside its box only (marker -6.22)
            float m0=0,m1=0,m2=0,m3=0;
            bool window=water.Hit && water.Up.LengthSquared()>.25 && HopelessWorlds.DryRoom.Window(cam.Position,water.Up,water.Depth,out m0,out m1,out m2,out m3);
            if(!window && GridWaterMask.Contains(cam.Position)) { UnderwaterEnvironmentPass.ClearCharacterEffects(); return; }
            if(HopelessWorlds.DryRoom.Easing && !HopelessWorlds.DryRoom.AirNow()) water.Depth=HopelessWorlds.DryRoom.Level;
            bool camIn=water.Hit && water.Depth>=.25 && water.Up.LengthSquared()>=.25;
            if(HopelessWorlds.DryRoom.AirNow() && !window && camIn) { UnderwaterEnvironmentPass.ClearCharacterEffects(); return; }
            var o=HopelessWorlds.WaterOptics.FrameOpticsOrDefault();
            HopelessWorlds.UnderParticles.LookCode=1f;
            if(!camIn)
            {
                UnderwaterEnvironmentPass.ClearCharacterEffects();
                // 2026-10-31 THIRD PERSON ABOVE THE WATER (owner: "everything needs to work in 3rd person as well"): the body's water,
                // seen from over it -- the eye's signed depth goes negative and the water's own look rides in the sprites (UnderParticles)
                var c0=Sandbox.Game.World.MySession.Static==null ? null : Sandbox.Game.World.MySession.Static.LocalCharacter;
                if(c0==null || c0.IsDead || c0.Parent!=null) return;
                Vector3D bp=c0.WorldMatrix.Translation+c0.WorldMatrix.Up*HopelessWorlds.UnderParticles.BodyMid;
                if(GridWaterMask.Contains(bp) || Vector3D.DistanceSquared(bp,cam.Position)>60*60) return;
                var bw=WaterBody.At(bp);
                if(!bw.Hit || bw.Frozen || bw.Depth<.05 || bw.Up.LengthSquared()<.25) return;
                double eyeS=HopelessWorlds.UnderParticles.SignedEyeDepth(cam.Position,bp,bw.Depth,bw.Up);
                if(eyeS>=.25) return;
                o=HopelessWorlds.WaterOptics.Of(MovingSurface.OpticsType(bw.Owner,bp));
                Vector3D sunD=(Vector3D)Sandbox.Game.World.MySector.DirectionToSunNormalized;
                HopelessWorlds.UnderParticles.LookCode=HopelessWorlds.UnderParticles.AboveLook(o,bw.Depth,Vector3D.Dot(sunD,Vector3D.Normalize(bw.Up)),
                    MovingSurface.SectorSunIntensity() ?? (float)HopelessWorlds.WaterOptics.DefaultSun,MovingSurface.ScatteredLight,MovingSurface.DirectLoss);
                water=bw; water.Depth=eyeS;
                HopelessWorlds.UnderParticles.AboveFrames++;
            }
            long t0=HopelessWorlds.UnderParticles.Begin();
            double speed=0,headDepth=-1; bool standing=false,sealedSuit=false;
            Vector3D? body=null; Vector3D visor=Vector3D.Zero, pack=Vector3D.Zero;   // 2026-10-31: the body's anchors, not the camera's
            var ch=Sandbox.Game.World.MySession.Static==null ? null : Sandbox.Game.World.MySession.Static.LocalCharacter;
            if(ch!=null && !ch.IsDead && ch.Parent==null)
            {
                if(ch.Physics!=null)
                {
                    speed=((Vector3D)ch.Physics.LinearVelocity).Length();
                    standing=ch.Physics.CharacterProxy!=null && ch.Physics.CharacterProxy.Supported;
                }
                sealedSuit=ch.OxygenComponent!=null && ch.OxygenComponent.HelmetEnabled;
                MatrixD head=ch.GetHeadMatrix(true,true,false,false,false), cw=ch.WorldMatrix;
                var hs=WaterBody.At(head.Translation);
                headDepth=hs.Hit ? hs.Depth : -1;
                if(HopelessWorlds.DryRoom.Easing) headDepth=HopelessWorlds.DryRoom.Level;
                visor=head.Translation+head.Backward*HopelessWorlds.UnderParticles.MouthBack+head.Down*HopelessWorlds.UnderParticles.MouthDown;   // the mouth (measured)
                body=cw.Translation+cw.Up*HopelessWorlds.UnderParticles.BodyMid;
            }
            Vector4 color; Vector3 normal; Vector2 uv; float refl;
            if (ch != null && ch.Physics != null) HopelessWorlds.UnderParticles.BodyVelocity = (Vector3D)ch.Physics.LinearVelocity;   // 2026-10-31 stage 2: the entry burst
            if (ch != null && !ch.IsDead && ch.Parent == null) { HopelessWorlds.UnderParticles.JetThrust = ch.JetpackComp != null ? ch.JetpackComp.FinalThrust.Length() : 0; HopelessWorlds.UnderParticles.JetThrustMax = Math.Max(HopelessWorlds.UnderParticles.JetThrustMax, HopelessWorlds.UnderParticles.JetThrust); HopelessWorlds.UnderParticles.JetRunning = ch.JetpackRunning && ch.JetpackComp != null && ch.JetpackComp.FinalThrust.LengthSquared() > 1f;   /* 2026-10-31: only while it pushes gas -- Running alone is just switched on (it stays on while swimming; the log showed the stream on at 0.08 m/s) */ HopelessWorlds.UnderParticles.JetPack = ch.WorldMatrix.Translation + ch.WorldMatrix.Up * 1.32 + ch.WorldMatrix.Backward * 0.26; }   // stage 3: the pack (Revale's place)
            if (ch != null && !ch.IsDead && ch.Parent == null && ch.CurrentWeapon != null && ch.CurrentWeapon.IsShooting)   // stage 4: a hand tool at work
            {
                var gun = ch.CurrentWeapon;
                var weld = gun as Sandbox.Game.Weapons.MyWelder; var grind = gun as Sandbox.Game.Weapons.MyAngleGrinder; var drill = gun as Sandbox.Game.Weapons.MyHandDrill;
                if (weld != null && weld.HasHitBlock) { HopelessWorlds.UnderParticles.ToolKind = 1; HopelessWorlds.UnderParticles.ToolAt = weld.GetMuzzlePosition(); }
                else if (grind != null && grind.HasHitBlock) { HopelessWorlds.UnderParticles.ToolKind = 2; HopelessWorlds.UnderParticles.ToolAt = grind.GetMuzzlePosition(); }
                else if (drill != null && drill.IsDrillingAnObject) { HopelessWorlds.UnderParticles.ToolKind = 3; HopelessWorlds.UnderParticles.ToolAt = drill.GetMuzzlePosition(); }
            }
            HopelessWorlds.UnderParticles.Constants(cam.Position,water.Up,water.Depth,Vector3D.Zero,WaterBody.Time,o,MoteGain,speed,standing,sealedSuit,headDepth,
                out color,out normal,out uv,out refl,body,visor,pack);
            if (camIn && !window)
                UnderwaterEnvironmentPass.PublishCharacterEffects(cam.Position, water.Up, water.Depth, WaterBody.Time);
            else
                UnderwaterEnvironmentPass.ClearCharacterEffects();
            SpriteSoft=HopelessWorlds.UnderParticles.LookCode;   // 2026-10-31: the water's look for every particle sprite below (1: the frame's fog)
            double plane=Math.Max(.1,cam.NearPlaneDistance*1.15), half=plane*Math.Tan(cam.FovWithZoom*.5)*1.03;   // in front of the wash
            double aspect=cam.ViewportSize.X/Math.Max(1,cam.ViewportSize.Y);
            var wm=cam.WorldMatrix;
            Vector3D centre=cam.Position+wm.Forward*plane, right=wm.Right*(half*aspect), upS=wm.Up*half;
            bool suppressLegacyShafts = (water.Owner == null || water.Owner.Liquid == HopelessWorlds.Liquids.WaterKind)
                && UnderwaterEnvironmentPass.IsDrawingThisFrame();
            bool drewMotes = false;
            if(window)
            {
                var box=new Vector3(m0,m1,m2); float soft=1f+(MoteGain>0 ? MoteGain : 0f);
                SpriteTri(centre-right-upS,centre+right-upS,centre+right+upS,uv,uv,uv,color,false,HopelessWorlds.RoomMask.MoteMarker,m3,box,soft);
                SpriteTri(centre-right-upS,centre+right+upS,centre-right+upS,uv,uv,uv,color,false,HopelessWorlds.RoomMask.MoteMarker,m3,box,soft);
                drewMotes = true;
                if(HopelessWorlds.UnderParticles.ShaftsOn && camIn && !suppressLegacyShafts)
                {
                    SpriteTri(centre-right-upS,centre+right-upS,centre+right+upS,uv,uv,uv,color,true,HopelessWorlds.UnderParticles.ShaftMarker,m3,box);
                    SpriteTri(centre-right-upS,centre+right+upS,centre-right+upS,uv,uv,uv,color,true,HopelessWorlds.UnderParticles.ShaftMarker,m3,box);
                }
            }
            else
            {
                // v0.2.6: when UnderwaterEnvironmentPass renders full 3D volumetric snow/plankton on liquid water,
                // skip the redundant legacy full-screen UnderParticles billboard so it never clouds Snell's window.
                if (!suppressLegacyShafts || !camIn)
                {
                    SpriteTri(centre-right-upS,centre+right-upS,centre+right+upS,uv,uv,uv,color,false,HopelessWorlds.UnderParticles.Marker,refl,normal);
                    SpriteTri(centre-right-upS,centre+right+upS,centre-right+upS,uv,uv,uv,color,false,HopelessWorlds.UnderParticles.Marker,refl,normal);
                    drewMotes = true;
                }
                if(HopelessWorlds.UnderParticles.ShaftsOn && camIn && !suppressLegacyShafts)
                {
                    SpriteTri(centre-right-upS,centre+right-upS,centre+right+upS,uv,uv,uv,color,true,HopelessWorlds.UnderParticles.ShaftMarker,refl,normal);
                    SpriteTri(centre-right-upS,centre+right+upS,centre-right+upS,uv,uv,uv,color,true,HopelessWorlds.UnderParticles.ShaftMarker,refl,normal);
                    drewMotes = true;
                }
            }
            if (drewMotes) MotesDrawn=1;
            // 2026-10-31: the breath / suit puff. Skip legacy BodyMarker when underfx draws character bubbles this frame.
            Vector4 bc; Vector2 buv; float brefl;
            if(!window && HopelessWorlds.UnderParticles.BodyConstants(cam.Position,water.Up,water.Depth,out bc,out buv,out brefl)
                && !(camIn && suppressLegacyShafts))
            {
                SpriteTri(centre-right-upS,centre+right-upS,centre+right+upS,buv,buv,buv,bc,false,HopelessWorlds.UnderParticles.BodyMarker,brefl,normal);
                SpriteTri(centre-right-upS,centre+right+upS,centre-right+upS,buv,buv,buv,bc,false,HopelessWorlds.UnderParticles.BodyMarker,brefl,normal);
                MotesDrawn=2;
            }
            // 2026-10-31 stage 2: entry burst / jetpack / tool sprites; skip when underfx draws them (keep for dry-room window view).
            if (window || !(camIn && suppressLegacyShafts))
            {
                for (int ei = 0; ei < HopelessWorlds.UnderParticles.EventCount; ei++)
                {
                    Vector4 ec; Vector2 euv; float erefl; Vector3 en;
                    if (!HopelessWorlds.UnderParticles.EventConstants(ei, cam.Position, water.Up, water.Depth, WaterBody.Time, out ec, out euv, out erefl, out en)) continue;
                    SpriteTri(centre - right - upS, centre + right - upS, centre + right + upS, euv, euv, euv, ec, false, HopelessWorlds.UnderParticles.EventMarker, erefl, en);
                    SpriteTri(centre - right - upS, centre + right + upS, centre - right + upS, euv, euv, euv, ec, false, HopelessWorlds.UnderParticles.EventMarker, erefl, en);
                }
            }
            {   // stage 4: the welder's arc lights the water -- the tool's event again, through the additive path (UnderParticles.ArcMarker)
                Vector4 ac; Vector2 auv; float arefl; Vector3 an;
                if (HopelessWorlds.UnderParticles.ArcBurning && HopelessWorlds.UnderParticles.EventConstants(6, cam.Position, water.Up, water.Depth, WaterBody.Time, out ac, out auv, out arefl, out an))
                {
                    SpriteTri(centre - right - upS, centre + right - upS, centre + right + upS, auv, auv, auv, ac, true, HopelessWorlds.UnderParticles.ArcMarker, arefl, an);
                    SpriteTri(centre - right - upS, centre + right + upS, centre - right + upS, auv, auv, auv, ac, true, HopelessWorlds.UnderParticles.ArcMarker, arefl, an);
                }
            }
            SpriteSoft=1f;
            HopelessWorlds.UnderParticles.End(t0,o,color,uv,WaterBody.Time);
        }

        struct Drop { internal Vector3D Pos, Velocity, Up; internal float Life, Total, Size; }
        static readonly Drop[] drops = new Drop[32];
        static double sprayTime, nextSpray;
        static int serial;
        static double nextCrest;
        static int crestCursor;
        // Randomly born white splash quads read as flashing wave caps in motion.
        // Keep the mechanism for diagnosis, but do not submit it by default;
        // the continuous crest shader supplies the visible whitecaps.
        internal static bool CrestSprayEnabled;
        internal static void CrestSpray(SurfaceFrame frame, ProjectedGrid grid, WaterLake lake, Vector3D eye)
        {
            if (!CrestSprayEnabled) return;
            double time=WaterBody.Time;
            if(sprayFault || !SpriteReady() || time<nextCrest) return;
            nextCrest=time+.12;
            // Reuse already computed vertices: no new wave evaluations or voxel queries.
            int born=0;
            for(int k=0;k<24 && born<2;k++)
            {
                crestCursor=(crestCursor+137)%frame.Pos.Length;
                int i=crestCursor;
                if(!grid.Hit[i] || !frame.Covered[i] || grid.Range[i]>24 || frame.Bed[i]<.12) continue;
                var up=Vector3D.Normalize(frame.Pos[i]-lake.Centre);
                if(Vector3D.Dot(eye-frame.Pos[i],up)<0) continue;
                double height=Vector3D.Dot(frame.Pos[i]-grid.P[i],up);
                var slope=up-(Vector3D)frame.Normal[i];
                if(height<.025 || slope.LengthSquared()<.035) continue;
                int j=serial++%drops.Length;
                drops[j]=new Drop {Pos=frame.Pos[i]+up*.025,Up=up,Velocity=up*1.6+slope*2,
                    Life=.65f,Total=.65f,Size=.085f}; born++;
            }
        }
        static bool sprayFault;
        internal static void DrawSpray()
        {
            if(sprayFault) return;
            try { DrawSprayCore(); }
            catch(Exception ex) { sprayFault=true; Log.Line("Revale spray disabled: " + ex); }
        }
        static void DrawSprayCore()
        {
            if (!SpriteReady() || MyAPIGateway.Session == null || MyAPIGateway.Session.Camera == null) return;
            var cam=MyAPIGateway.Session.Camera;
            double time=WaterBody.Time;
            if(time<sprayTime) { Array.Clear(drops,0,drops.Length); foreach(var wake in wakes)wake.Life=0; nextWake=nextSpray=nextCrest=0; }
            double dt=Math.Max(0,Math.Min(.05,time-sprayTime)); sprayTime=time;
            UnderwaterTint();
            UnderwaterMotes();
            DrawWakes(time,dt,cam.Position);
            var ch=MyAPIGateway.Session.Player == null ? null : MyAPIGateway.Session.Player.Character;
            var pos = ch != null ? ch.GetPosition() : Vector3D.Zero;
            var w = ch != null && !ch.IsDead && ch.Parent == null ? WaterBody.At(pos) : default(WaterSample);
            bool swimmer = w.Hit && !w.Frozen && !GpuWater.Owns(w.Owner) &&
                !GridWaterMask.ExcludesCharacter(pos, w.Up, w.Depth) &&
                Vector3D.DistanceSquared(pos, cam.Position) < 1600;
            if(swimmer)
            {
                // A small contact collar follows the actual sampled wave height,
                // even when the swimmer is nearly stationary. Draw it every frame;
                // the slower splash birth timer below must not make it blink.
                var character=ch as MyCharacter;
                var def=character != null ? character.Definition : null;
                double height=def != null && def.CharacterHeight > 1f ? def.CharacterHeight : 1.8;
                if(w.Depth>.08 && w.Depth<height-.08)
                {
                    Vector3D up=Vector3D.Normalize(w.Up);
                    Vector3D right=cam.WorldMatrix.Right-up*Vector3D.Dot(cam.WorldMatrix.Right,up);
                    if(right.LengthSquared()>.25)
                    {
                        right=Vector3D.Normalize(right);
                        Vector3D forward=Vector3D.Cross(up,right);
                        Vector3D centre=pos+up*(w.Depth+.035);
                        float light=.40f+.42f*Math.Max(0,Vector3.Dot((Vector3)up,MySector.DirectionToSunNormalized));
                        Sprite(centre,right*.75,forward*.58,
                            new Vector4(light,light,light,.38f),false,-3.9f,0,(Vector3)up);
                    }
                }
            }
            if(swimmer && ch.Physics != null && time >= nextSpray)
            {
                nextSpray=time+.065;
                var vel=(Vector3D)ch.Physics.LinearVelocity;
                var lateral=vel-w.Up*Vector3D.Dot(vel,w.Up);
                double speed=lateral.Length();
                if(w.Depth>.15 && w.Depth<2 && speed>.25)
                    BirthWake(pos+w.Up*w.Depth,w.Up,lateral/speed,time);
                if(w.Depth>.15 && w.Depth<2 && speed>.8)
                {
                    for(int k=0;k<2;k++)
                    {
                        int j=serial++%drops.Length;
                        double a=serial*2.399963;
                        var side=ch.WorldMatrix.Right*Math.Cos(a)+ch.WorldMatrix.Forward*Math.Sin(a);
                        drops[j]=new Drop { Pos=pos+w.Up*(w.Depth+.025)+side*.25,
                            Velocity=lateral*.22+side*.9+w.Up*(1.8+.4*Math.Sin(a)), Up=w.Up,
                            Life=.8f, Total=.8f, Size=.12f+(serial%4)*.025f };
                    }
                }
            }
            float daylight;
            for(int j=0;j<drops.Length;j++)
            {
                if(drops[j].Life<=0) continue;
                var d=drops[j]; d.Life-=(float)dt; d.Velocity-=d.Up*(9.81*dt); d.Pos+=d.Velocity*dt; drops[j]=d;
                if(GridWaterMask.Contains(d.Pos)) continue;
                float fade=Math.Max(0,Math.Min(1,d.Life/.18f))*Math.Min(1,(d.Total-d.Life)/.06f);
                // Lighting follows planetary up, never the camera orientation.
                daylight=Math.Max(0,Vector3.Dot((Vector3)d.Up,MySector.DirectionToSunNormalized));
                float light=.16f+1.15f*daylight;
                Sprite(d.Pos,cam.WorldMatrix.Right*d.Size,cam.WorldMatrix.Up*(d.Size*1.5),
                    new Vector4(light,light,light,.95f*fade),false);
            }
        }

        static MyTransparentMaterial MakeFoamMaterial() { return MakeMaterial(FoamMaterial,foamPath); }
        static MyTransparentMaterial MakeMaterial() { return MakeMaterial(Material,"Textures\\Particles\\WhiteBlock.dds"); }
        static MyTransparentMaterial MakeMaterial(MyStringId material, string texture)
        {
            return new MyTransparentMaterial(material, MyTransparentMaterialTextureType.FileTexture,
                texture, texture,
                1f, false, false, Vector4.One, Vector4.Zero, Vector4.Zero, Vector4.One,
                false, false, useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f,
                alphaSaturation: 1f, reflectivity: 0f, alphaCutout: false, targetSize: null,
                fresnel: 1f, reflectionShadow: 0f, gloss: 0f, glossTextureAdd: 0f, specularColorFactor: 0f);
        }

        static void Tri(Vector3D a, Vector3D b, Vector3D c, Vector3 up, float depth, float phaseFrame,
            float bearing, float phase, float waveK, float waveAmp)
        {
            MyTriangleBillboard bb;
            MyRenderProxy.TriangleBillboardsPoolWrite.AllocateOrCreate(out bb);
            bb.Position0 = a; bb.Position1 = b; bb.Position2 = c; bb.Position3 = a;
            bb.UV0 = bb.UV1 = bb.UV2 = new Vector2(waveK, 0);
            bb.Normal0 = up;
            // Carry the same direct-light control used by underwater sunlight/fog.
            bb.Color = new Vector4((float)MovingSurface.DirectLoss, bearing, phase, depth);
            bb.AlphaCutout = -9f;
            bb.Reflectivity = phaseFrame;
            bb.BlendType = MyBillboard.BlendTypeEnum.AdditiveBottom;
            bb.Material = Material; bb.ColorIntensity = 1f;
            bb.CustomViewProjection = -1; bb.ParentID = uint.MaxValue;
            bb.LocalType = MyBillboard.LocalTypeEnum.Custom;
            bb.SoftParticleDistanceScale = waveAmp; bb.DistanceSquared = .0625f;
            MyRenderProxy.AddBillboard(bb);
        }
    }
}

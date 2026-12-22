// 0.6.3, Revale's look pass: the parts that can be checked off the game.
using System;
using System.IO;
using System.Reflection;
using HopelessWater;
using VRageMath;
using VRageRender;
using VRage.Utils;

static class LookPassCheck
{
    static int fails;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what); if (!ok) fails++; }

    static int Main()
    {
        Check(Revale.WaterVisuals.VisualSupport.UnderwaterBlend(false,20)==0 &&
              Revale.WaterVisuals.VisualSupport.UnderwaterBlend(true,-.1)==0 &&
              Revale.WaterVisuals.VisualSupport.UnderwaterBlend(true,.002)==0 &&
              Revale.WaterVisuals.VisualSupport.UnderwaterBlend(true,.0021)>0 && Revale.WaterVisuals.VisualSupport.UnderwaterBlend(true,.0021)<1e-6f,
              "underwater tint absent outside water and at or above the 0.002 m waterline, present (and ~0) just under it");
        float tintNear=Revale.WaterVisuals.VisualSupport.UnderwaterBlend(true,.1);
        float tintDeep=Revale.WaterVisuals.VisualSupport.UnderwaterBlend(true,2);
        Check(tintNear>0 && tintNear<.05 && tintDeep>.38f && tintDeep<.48f,
              "underwater tint fades in smoothly and stays bounded");
        float lastTint=0; bool monotonic=true;
        for(int i=0;i<1000;i++){float value=Revale.WaterVisuals.VisualSupport.UnderwaterBlend(true,i*.1);monotonic &= value>=lastTint && value<=.48f;lastTint=value;}
        Check(monotonic,"tint monotonic and bounded across 1000 depths");
        Revale.WaterVisuals.VisualSupport.Immersion=0;
        Check(Revale.WaterVisuals.VisualSupport.UnderwaterBlend(true,20)==0,"zero immersion disables tint");
        Revale.WaterVisuals.VisualSupport.Immersion=1;
        var mix=new Revale.WaterAudio.AudioModel();
        mix.Tick(.1,false,0,0,0,true,-1,0,0,true,false);
        Check(!mix.Step && !mix.Splash && mix.Ocean==0 && mix.Underwater==0,"dry stationary state is silent");
        mix.Tick(.1,true,1,1,1,true,.5,0,-6,false,false);
        Check(mix.Splash && mix.SplashGain>0 && mix.Underwater>0,"fast water entry splashes and starts underwater bed");
        mix.Tick(.1,true,.1,1,1,true,-.05,0,6,false,false);
        Check(!mix.Splash,"surface hysteresis prevents repeated wave splashes");
        mix.Reset();mix.Tick(.1,false,0,0,0,true,.4,0,8,true,false);
        Check(!mix.Splash,"spawning in water does not splash");
        int steps=0; for(int i=0;i<60;i++){mix.Tick(1.0/60,false,0,1,1,true,.4,2,0,true,false);if(mix.Step)steps++;}
        Check(steps==1,"distance driven wading makes one step per 1.25 m, not per frame");
        for(int i=0;i<20;i++)mix.Tick(.1,false,0,1,0,true,.4,16,0,false,true);
        Check(mix.Skim>.7f && !mix.Step,"jetpack skimming makes rush, not footsteps");
        for(int i=0;i<30;i++)mix.Tick(.1,false,0,0,0,false,0,0,0,false,false);
        Check(mix.Skim<.001f && mix.Ocean<.001f && !mix.Splash,"leaving water fades beds without false splash");
        mix.Reset();int airSteps=0;
        for(int i=0;i<60;i++){mix.Tick(1.0/60,false,0,1,1,true,.4,3,0,false,false);if(mix.Step)airSteps++;}
        Check(airSteps==0,"swimming without ground contact cannot make footsteps");
        mix.Reset();mix.Tick(.1,false,0,1,1,true,.5,0,0,false,false);
        for(int i=0;i<6;i++)mix.Tick(.1,false,0,1,1,true,.5,0,0,false,false);
        mix.Tick(.1,false,0,1,1,true,-.3,0,5,false,true);
        Check(mix.Splash,"fast water exit splashes once");
        Check(!mix.SplashEntry,"water exit is not treated as a body entry");
        mix.Reset();mix.Tick(.1,false,0,1,1,true,-1,0,0,true,false);
        mix.Tick(.1,true,.3,1,1,true,.5,0,-2,false,false);
        float entryGain=mix.SplashGain;
        Check(mix.Splash && mix.SplashEntry && entryGain>=.5f,"slow body entry is still full-size and flagged as entry");
        for(int i=0;i<6;i++)mix.Tick(.1,true,.3,1,1,true,.5,0,0,false,false);
        mix.Tick(.1,false,0,1,1,true,-.3,0,2,false,false);
        Check(mix.Splash && !mix.SplashEntry && mix.SplashGain<entryGain,"exit at the same speed is lighter than entry");
        bool budget=true,legacy=true;
        foreach(float pri in new[]{0f,.3f,.8f,1f,1.5f})foreach(float oth in new[]{0f,.5f,1f,2f,3f})
        {
            float ps,os=Revale.WaterAudio.AudioModel.OtherScale(pri,oth,out ps);
            budget&=pri*ps+oth*os<=1.0001f && os>=0 && ps>0;
            if(pri==0)legacy&=Math.Abs(os-1/Math.Max(1,oth))<1e-6;
            if(pri>0 && pri<=1)budget&=ps==1;
        }
        Check(budget,"priority mix keeps summed gain within 1 and entries at full level");
        Check(legacy,"without a priority sound the mix equals the previous headroom policy");
        float ducked=Revale.WaterAudio.AudioModel.Duck(1,.2f,.016),released=Revale.WaterAudio.AudioModel.Duck(.2f,1,.016);
        Check(ducked==.2f && released>.2f && released<1 && Revale.WaterAudio.AudioModel.Duck(.5f,1,0)==.5f,"beds duck immediately and release smoothly");
        foreach(string clip in new[]{"underwater","ocean","shore","skim","steps0","steps1","steps2","steps3","splash0","splash1","entry0","entry1"})
        using(var stream=typeof(Revale.WaterAudio.AudioModel).Assembly.GetManifestResourceStream("Revale.WaterAudio."+clip+".pcm"))
            Check(stream!=null && stream.Length>480 && stream.Length%2==0,"PCM asset embedded: "+clip);
        using(var foam=typeof(Revale.WaterVisuals.VisualSupport).Assembly.GetManifestResourceStream("Revale.WaterVisuals.RevaleFoam.dds"))
        {
            Check(foam!=null && foam.Length>300000 && foam.ReadByte()==68 && foam.ReadByte()==68 && foam.ReadByte()==83,
                  "foam DDS embedded in the built plugin, including mip chain");
        }
        var coast = HopelessWorlds.WaterOptics.Of(HopelessWorlds.WaterType.Coastal);
        var open = HopelessWorlds.WaterOptics.Of(HopelessWorlds.WaterType.CoolOpen);
        Check(open.Ocean.Z > open.Ocean.Y && open.Ocean.Y > open.Ocean.X && coast.Ocean.Y > open.Ocean.Y && coast.Ocean.Z > coast.Ocean.Y,
              "open ocean stays blue-led and coastal shallows carry more turquoise");
        // 1. Two materials asked for: both are added on the render thread's next message, neither is lost.
        {
            var prefix = typeof(RenderBridge).GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic);
            Func<string, Func<MyTransparentMaterial>> make = n => () => new MyTransparentMaterial(MyStringId.GetOrCompute(n), MyTransparentMaterialTextureType.FileTexture,
                "Textures\\Particles\\WhiteBlock.dds", "Textures\\Particles\\WhiteBlock.dds", 1f, false, false, Vector4.One, Vector4.Zero, Vector4.Zero, Vector4.One,
                false, false, useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f, alphaSaturation: 1f, reflectivity: 0f, alphaCutout: false, targetSize: null,
                fresnel: 1f, reflectionShadow: 0f, gloss: 0f, glossTextureAdd: 0f, specularColorFactor: 0f);
            RenderBridge.RequestTransparent("LookPassCheck_A", make("LookPassCheck_A"));
            RenderBridge.RequestTransparent("LookPassCheck_B", make("LookPassCheck_B"));
            bool before = RenderBridge.TransparentReady("LookPassCheck_A") || RenderBridge.TransparentReady("LookPassCheck_B");
            prefix.Invoke(null, new object[] { null });
            bool a = RenderBridge.TransparentReady("LookPassCheck_A"), b = RenderBridge.TransparentReady("LookPassCheck_B");
            bool inTable = MyTransparentMaterials.ContainsMaterial(MyStringId.GetOrCompute("LookPassCheck_A")) && MyTransparentMaterials.ContainsMaterial(MyStringId.GetOrCompute("LookPassCheck_B"));
            Check(!before && a && b && inTable, "two billboard materials asked for in a row: both added on the render thread's next message (the lake's would have been dropped by 0.6.2's single slot)");
        }
        // 2. The grid's rows follow gravity: unrolled, nothing changes; rolled, the rows lie along the horizon
        //    and the spans still cover every corner of the screen.
        {
            var centre = Vector3D.Zero; var eye = new Vector3D(0, 60010, 0); var radial = Vector3D.Up;
            var fwd = Vector3D.Normalize(new Vector3D(0, -0.3, -1));
            var right0 = Vector3D.Normalize(Vector3D.Cross(fwd, radial)); var up0 = Vector3D.Cross(right0, fwd);
            double tanX = 0.9, tanY = 0.55;
            Vector3D h, v; double sh, sv;
            ProjectedGrid.HorizonAxes(eye, fwd, right0, up0, centre, tanX, tanY, out h, out v, out sh, out sv);
            Check((h - right0).Length() < 1e-9 && (v - up0).Length() < 1e-9 && Math.Abs(sh - tanX) < 1e-9 && Math.Abs(sv - tanY) < 1e-9, "a level camera keeps its own axes and spans");
            double worstCover = 0, worstLevel = 0;
            for (int deg = -170; deg <= 170; deg += 10)
            {
                double a = deg * Math.PI / 180;
                var right = right0 * Math.Cos(a) + up0 * Math.Sin(a); var up = -right0 * Math.Sin(a) + up0 * Math.Cos(a);
                ProjectedGrid.HorizonAxes(eye, fwd, right, up, centre, tanX, tanY, out h, out v, out sh, out sv);
                worstLevel = Math.Max(worstLevel, Math.Abs(Vector3D.Dot(h, radial)));
                if (Vector3D.Dot(v, radial) < 0) worstLevel = 9;
                foreach (var cx in new[] { -1, 1 }) foreach (var cy in new[] { -1, 1 })
                {
                    var off = right * (cx * tanX) + up * (cy * tanY);   // a screen corner, in the image plane
                    double x = Math.Abs(Vector3D.Dot(off, h)) / sh, y = Math.Abs(Vector3D.Dot(off, v)) / sv;
                    worstCover = Math.Max(worstCover, Math.Max(x, y));
                }
            }
            Check(worstLevel < 1e-9, "a rolled camera (-170..170 degrees): the rows lie along the horizon and the columns point up the planet (worst tilt " + worstLevel.ToString("0e0") + ")");
            Check(worstCover <= 1 + 1e-9, "every corner of the rolled screen lies inside the grid's spans (worst " + worstCover.ToString("0.000000") + " of the span)");
        }
        // Visual revision: integration contracts plus exhaustive phase-frame round trip.
        {
            string s = HopelessWorlds.Pixels.Water();   // 0.7.0: the shared shader (Revale's visual43 merged into it)
            Check(s.Contains("HW_UnpackUp(bd.reflective)") && !s.Contains("xshore") && !s.Contains("ddx(thickM)") && !s.Contains("round(up *"), "one lake frame; no screen-gradient or triangle-snapped world phase");
            Check(s.Contains("float2 gd = gDetail;") && s.Contains("elevation > 0 ?") && s.Contains("HW_FLOOR = 0.0"), "underside slope fix, below-water swash bypass, crystal-clear opacity floor");
            Check(s.Contains("HW_ReceiverCaustics") && s.Contains("defined(SOFT_PARTICLE) && !defined(OIT)")
                && s.Contains("60 - range") && s.Contains("50 - submerged"),
                "receiver caustics require bound depth, additive path and bounded range");
            Check(s.Contains("HW_EyeDepthIn = -1e6") && s.Contains("bool HW_EyeUnder(float3 V, float3 up)")
                && s.Contains("(HW_EyeDepthIn > -1e5) ? (HW_EyeDepthIn > 0.002) : (dot(V, up) < 0)"),
                "HW_EyeDepthIn sentinel is -1e6 and HW_EyeUnder uses packed depth with dot(V, up) fallback");
            Check(s.Contains("eyeDepth <= 0.002") && s.Contains("!HW_UnderIsWater(frame_.Fog.density)")
                && !s.Contains("sin(uv.x * 38.0"),
                "wash veil rejects air/untagged fog and midwater has no plastic-bottle sin() rings");
            double worst = 1;
            for (int lat = -89; lat <= 89; lat += 3) for (int lon = -180; lon < 180; lon += 3)
            {
                double a = lat * Math.PI / 180, b = lon * Math.PI / 180;
                var n = new Vector3((float)(Math.Cos(a)*Math.Cos(b)), (float)(Math.Cos(a)*Math.Sin(b)), (float)Math.Sin(a));
                float code = Revale.WaterVisuals.VisualSupport.PackUp(n);
                var d = Revale.WaterVisuals.VisualSupport.UnpackUp(code);
                worst = Math.Min(worst, Vector3.Dot(n, d));
            }
            Check(worst > .99999, "7200 lake phase frames round-trip (worst dot " + worst + ")");
        }
        {
            // Far from the origin, as on a planet: anchoring must survive large world coordinates.
            var up=Vector3D.Normalize(new Vector3D(.3,.9,.1));
            var fwd=Vector3D.Normalize(new Vector3D(1,0,-.2));
            var eyeA=new Vector3D(1034567.25,-38211.5,612003.75);
            var bufA=new Revale.WaterVisuals.UnderwaterModel.Mote[Revale.WaterVisuals.UnderwaterModel.MaxMotes];
            var bufB=new Revale.WaterVisuals.UnderwaterModel.Mote[Revale.WaterVisuals.UnderwaterModel.MaxMotes];
            int na=Revale.WaterVisuals.UnderwaterModel.Collect(eyeA,fwd,up,4,100,bufA);
            var eyeB=eyeA+fwd*1.5;                                   // swim 1.5 m forward, same instant
            int nb=Revale.WaterVisuals.UnderwaterModel.Collect(eyeB,fwd,up,4-Vector3D.Dot(fwd*1.5,up),100,bufB);
            int shared=0;
            for(int i=0;i<nb;i++)for(int j=0;j<na;j++)if(Vector3D.DistanceSquared(bufB[i].Pos,bufA[j].Pos)<1e-12){shared++;break;}
            Check(na>60 && na<Revale.WaterVisuals.UnderwaterModel.MaxMotes,"particulates populate the view without hitting the cap ("+na+")");
            Check(shared>nb/2,"particulates stay anchored in the world when the camera moves ("+shared+" of "+nb+" identical)");
            bool bounded=true;
            for(int i=0;i<na;i++){var m=bufA[i];bounded&=m.Depth>=.15 && m.Distance<=Revale.WaterVisuals.UnderwaterModel.Radius && m.Alpha>0 && m.Alpha<=1 && m.Size>0 && Vector3D.Dot(m.Pos-eyeA,fwd)>=.1;}
            Check(bounded,"particulates are under the surface, in front, within range, with bounded alpha");
            int shallow=Revale.WaterVisuals.UnderwaterModel.Collect(eyeA,up,up,.3,100,bufB);
            bool wet=true;
            for(int i=0;i<shallow;i++)wet&=.3-Vector3D.Dot(bufB[i].Pos-eyeA,up)>=.15-1e-9;
            Check(wet && shallow<10,"looking up from 0.3 m shows no particulates above the water ("+shallow+" in the 15 cm below it)");
            int later=Revale.WaterVisuals.UnderwaterModel.Collect(eyeA,fwd,up,4,103,bufB);
            double worst=0;
            for(int i=0;i<na;i++){if(bufA[i].Distance>4 || bufA[i].Depth<1 || bufA[i].Distance<1.2 || Vector3D.Dot(bufA[i].Pos-eyeA,fwd)<.6)continue;double best=1e9;for(int j=0;j<later;j++)best=Math.Min(best,Vector3D.DistanceSquared(bufA[i].Pos,bufB[j].Pos));worst=Math.Max(worst,best);}
            Check(Math.Sqrt(worst)<=Revale.WaterVisuals.UnderwaterModel.Wander*2*Math.Sqrt(3)+1e-9,"particulates wander a few centimetres, never drift away");
        }
        {
            double s0=Revale.WaterVisuals.UnderwaterModel.SunLeft(0,.8,.12,.1),s5=Revale.WaterVisuals.UnderwaterModel.SunLeft(5,.8,.12,.1),
                   s10=Revale.WaterVisuals.UnderwaterModel.SunLeft(10,.8,.12,.1),low=Revale.WaterVisuals.UnderwaterModel.SunLeft(5,.2,.12,.1),
                   deep=Revale.WaterVisuals.UnderwaterModel.SunLeft(200,.8,.12,.1);
            Check(s0==1 && s5<1 && s10<s5 && low<s5 && deep==.1,"sunlight under water falls with depth and low sun, from 1 at the surface to the floor");
        }
        {
            // The sector sun intensity must resolve in the real assemblies, or the sunlight loss stays off.
            var read=typeof(MovingSurface).GetMethod("SectorSunIntensity",BindingFlags.Static|BindingFlags.NonPublic);
            object v=read==null ? null : read.Invoke(null,null);
            Check(v is float,"MySector.SunProperties.SunIntensity resolves for underwater sunlight");
            Check(typeof(VRage.Game.ModAPI.IMyWeatherEffects).GetProperty("SunIntensityOverride")!=null,"weather API offers SunIntensityOverride");
        }
        {
            string dir=Path.Combine(Path.GetTempPath(),"hw-assets-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(dir,"audio"));
            File.WriteAllBytes(Path.Combine(dir,"audio","probe.pcm"),new byte[]{1,2,3,4});
            HopelessWater.PluginAssets.Set(new System.Collections.Generic.Dictionary<string,string>{{"Assets",dir}});
            using(var s=HopelessWater.PluginAssets.Open("Not.Embedded.probe.pcm","Assets","audio/probe.pcm"))
                Check(s!=null && s.Length==4,"Pulsar source build: assets load from the asset folder when not embedded");
            Check(HopelessWater.PluginAssets.Open("Not.Embedded.none","Assets","audio/none.pcm")==null &&
                  HopelessWater.PluginAssets.Open("Not.Embedded.none","Shaders","x.hlsli")==null,"missing asset or folder gives null, not an exception");
            using(var e=HopelessWater.PluginAssets.Open("Revale.WaterAudio.entry0.pcm","Assets","audio/not-there.pcm"))
                Check(e!=null && e.Length>480,"the embedded resource is preferred when the DLL has it");
            HopelessWater.PluginAssets.Set(null);
            Directory.Delete(dir,true);
        }
        {
            var upA=new Vector3D(0,1,0);
            var over=Revale.WaterVisuals.UnderwaterModel.ApparentSun(upA,upA);
            var low=Revale.WaterVisuals.UnderwaterModel.ApparentSun(Vector3D.Normalize(new Vector3D(1,.0001,0)),upA);
            double edge=Math.Acos(Vector3D.Dot(low,upA))*180/Math.PI;
            Check(Vector3D.Dot(over,upA)>.9999 && Math.Abs(edge-48.6)<.2 && Math.Abs(low.Length()-1)<1e-9,"the sun seen from under water sits inside Snell's window (horizon sun at "+edge.ToString("0.0")+" deg)");
        }
        {
            // Stand-in with the anchors FogShader.Patch needs (not the game's file; the real one is patched in game).
            string fogGame="#ifndef FOG_H__\r\n#define FOG_H__\r\nfloat FogUniform(float dist, float density) { return 1 - exp(-dist * density); }\r\nfloat3 Fog(float3 color, float3 fogColor, float dist, float fogMultiplier)\r\n{\r\n    float b = frame_.Fog.density;\r\n    float fog0 = fogMultiplier * FogUniform(dist, b);\r\n    return lerp(color, fogColor, fog0);\r\n}\r\n#endif\r\n";
            string why;
            string fog=HopelessWorlds.FogShader.Patch(fogGame,out why);
            Check(fog!=null && fog.Contains("float3 fog0 = fogMultiplier * (1 - exp(-dist * b * hwSpec));") && fog.Contains("fogColor *= (hwSpec.r != 1.0 || hwSpec.b != 1.0) ? HW_FOG_GAIN : 1.0;") && fog.Contains("float3 hwSpec = HW_FogSpectrum(b);") && fog.Contains("float FogUniform(float dist, float density)"),"the game's Fog.hlsli becomes per-channel, FogUniform untouched");
            string again; Check(HopelessWorlds.FogShader.Patch(fog,out again)==null && again=="already patched","the fog patch is not applied twice");
            string other; Check(HopelessWorlds.FogShader.Patch(fogGame.Replace("FogUniform(dist, b)","FogUniform(dist, b * 2)"),out other)==null && other!=null,"a changed Fog.hlsli is left alone, with the reason");
            float tagged=HopelessWorlds.FogShader.FogTag(.15);
            double frac=tagged*1000.0-Math.Floor(tagged*1000.0);
            Check(Math.Abs(frac-.0371)<.002 && Math.Abs(tagged-.15)<1e-4,"the density tag survives float precision ("+frac.ToString("0.00000")+")");
            // A fake shader tree: Lighting/LightDir.hlsl -> <Lighting/LightingModel.hlsli> -> "Fog.hlsli";
            // a #pragma once header included twice; a C++-only include that does not exist.
            string root=Path.Combine(Path.GetTempPath(),"hwfog");
            var files=new System.Collections.Generic.Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){
                {Path.GetFullPath(Path.Combine(root,"Lighting/LightDir.hlsl")),"#include <Frame.hlsli>\n#include <Lighting/LightingModel.hlsli>\n#if 0\n#include \"xnamath.h\"\n#endif\nfloat4 main():SV_Target{return 0;}\n"},
                {Path.GetFullPath(Path.Combine(root,"Frame.hlsli")),"#pragma once\nstruct F{};\n"},
                {Path.GetFullPath(Path.Combine(root,"Lighting/LightingModel.hlsli")),"#include \"../Frame.hlsli\"\n#include \"Fog.hlsli\"\nfloat3 Lit(){return 0;}\n"},
                {Path.GetFullPath(Path.Combine(root,"Lighting/Fog.hlsli")),fogGame},
                {Path.GetFullPath(Path.Combine(root,"Other.hlsl")),"#include <Frame.hlsli>\nfloat4 main():SV_Target{return 1;}\n"}};
            Func<string,string> read=p=>{string t;return files.TryGetValue(Path.GetFullPath(p),out t)?t:null;};
            string inl=HopelessWorlds.FogShader.Inline(root,"Lighting/LightDir.hlsl",read,fog,out why);
            Check(inl!=null && why==null && inl.Contains("HW_FogSpectrum") && !inl.Contains("FogUniform(dist, b);") && !inl.Contains("#include <Lighting") && inl.Contains("#include \"xnamath.h\""),"a fog shader gets its includes pasted in, the per-channel fog in place, unresolved C++ includes kept");
            int frames=inl.Split(new[]{"struct F{};"},StringSplitOptions.None).Length-1;
            Check(frames==1,"#pragma once headers are pasted once ("+frames+")");
            string none=HopelessWorlds.FogShader.Inline(root,"Other.hlsl",read,fog,out why);
            Check(none==null && why==null,"a shader without the fog is left to the game");
        }
        {
            string why2;
            string fog2=HopelessWorlds.FogShader.Patch("#ifndef FOG_H__\n#define FOG_H__\nfloat FogUniform(float dist, float density) { return 1 - exp(-dist * density); }\nfloat3 Fog(float3 color, float3 fogColor, float dist, float fogMultiplier)\n{\n    float b = frame_.Fog.density;\n    float fog0 = fogMultiplier * FogUniform(dist, b);\n    return lerp(color, fogColor, fog0);\n}\n#endif\n",out why2);
            Check(fog2!=null && fog2.Contains("float3 HW_FogWater(float3 color, float dist, float3 position)") && fog2.IndexOf("HW_FogWater")<fog2.LastIndexOf("#endif"),"the patched fog carries the water-path function inside its include guard");
            // 2026-10-31: the colour route is OFF (the engine passes the fog colour as bytes read as sRGB; the sky/atmo route carries up)
            var rnd=new Random(5); bool none=true;
            for(int i=0;i<2000;i++)
            {
                double bright=0.02+rnd.NextDouble()*2;
                float r,g,b; HopelessWorlds.FogShader.EncodeColour(bright,out r,out g,out b);
                double ux,uy,uz,d;
                none&=!HopelessWorlds.FogShader.Decode(r,g,b,HopelessWorlds.FogShader.EncodeMult(rnd.NextDouble()*120),out ux,out uy,out uz,out d);
            }
            Check(none && fog2.Contains("ok.x = false;"),"the fog colour no longer carries the up vector (bytes cannot); the shader's colour route is off");
            double a,bq,cq,dq;
            Check(!HopelessWorlds.FogShader.Decode(.01f,.05f,.1f,1f,out a,out bq,out cq,out dq) && !HopelessWorlds.FogShader.Decode(.0026f,.0189f,.0365f,.8f,out a,out bq,out cq,out dq),"an ordinary fog colour or a scaled multiplier does not decode (plain fog)");
        }
        {
            float dbg=HopelessWorlds.FogShader.FogTag(.15,true);
            double fd=dbg*1000.0-Math.Floor(dbg*1000.0);
            Check(Math.Abs(fd-.0471)<.002 && Math.Abs(dbg-.15)<1e-4,"the fog debug tag is distinct and survives float precision ("+fd.ToString("0.00000")+")");
        }
        {
            var rnd2=new Random(9); bool ok2=true; double w2=0,wd2=0;
            for(int i=0;i<2000;i++)
            {
                double x=rnd2.NextDouble()*2-1,y=rnd2.NextDouble()*2-1,z=rnd2.NextDouble()*2-1,l=Math.Sqrt(x*x+y*y+z*z); if(l<1e-3)continue; x/=l;y/=l;z/=l;
                double depth=rnd2.NextDouble()*300;
                float sky=HopelessWorlds.FogShader.EncodeSky(depth), atmo=HopelessWorlds.FogShader.EncodeAtmo(x,y,z);
                double ux,uy,uz,d;
                ok2&=HopelessWorlds.FogShader.DecodeSkyAtmo(sky,atmo,out ux,out uy,out uz,out d) && sky<=3.1e-3f && atmo<=3.3e-3f;
                w2=Math.Max(w2,Math.Acos(Math.Min(1,ux*x+uy*y+uz*z))*180/Math.PI); wd2=Math.Max(wd2,Math.Abs(d-depth));
            }
            Check(ok2 && w2<0.25 && wd2<=0.0051,"up and depth also survive as tiny skybox/atmosphere fog amounts (worst "+w2.ToString("0.000")+" deg, "+wd2.ToString("0.0000")+" m; amounts <= 0.33%)");
            double a3,b3,c3,d3;
            Check(!HopelessWorlds.FogShader.DecodeSkyAtmo(0f,0f,out a3,out b3,out c3,out d3) && !HopelessWorlds.FogShader.DecodeSkyAtmo(1f,1f,out a3,out b3,out c3,out d3) && !HopelessWorlds.FogShader.DecodeSkyAtmo(HopelessWorlds.FogShader.EncodeSky(5)*.5f,HopelessWorlds.FogShader.EncodeAtmo(0,0,1),out a3,out b3,out c3,out d3),"ordinary or scaled sky/atmo amounts do not decode");
        }
        // Optional real-game FXC gate: emit the exact generated lighting source, not a hand-edited copy.
        {
            string root=Environment.GetEnvironmentVariable("HW_FOG_GATE_ROOT");
            string output=Environment.GetEnvironmentVariable("HW_FOG_GATE_OUT");
            if(root!=null && output!=null)
            {
                string why;
                string fog=HopelessWorlds.FogShader.Patch(File.ReadAllText(Path.Combine(root,"Lighting/Fog.hlsli")),out why);
                Check(fog!=null,"real game Fog.hlsli accepts the patch: "+why);
                if(fog!=null)
                {
                    string[] files={"Decals/Decals.hlsl", "Geometry/Materials/AlphaMasked/Pixel.hlsl",
                        "Geometry/Materials/Glass/Pixel.hlsl", "Geometry/Materials/Standard/Pixel.hlsl",
                        "Lighting/LightDir.hlsl", "Lighting/LightPoint.hlsl", "Lighting/LightSpot.hlsl",
                        "Transparent/Atmosphere/AtmosphereEnv.hlsl", "Transparent/Atmosphere/AtmosphereGBuffer.hlsl",
                        "Transparent/Clouds/Clouds.hlsl", "Transparent/GPUParticles/Render.hlsl",
                        "Geometry/Materials/TriplanarSingle/Pixel.hlsl", "Geometry/Materials/TriplanarMulti/Pixel.hlsl"};
                    Directory.CreateDirectory(output);
                    foreach(string file in files)
                    {
                        string shader=HopelessWorlds.FogShader.Inline(root,file,
                            p=>File.Exists(p)?File.ReadAllText(p):null,fog,out why);
                        Check(shader!=null && why==null && (!file.Contains("Triplanar") ||
                              (shader.Contains("HW_HideDistantVoxel") && shader.Contains("if (HW_HideDistantVoxel(pixel)) discard;") &&
                               shader.Contains("pixel.custom.distance < 50000.0"))) &&
                              (file!="Transparent/Atmosphere/AtmosphereGBuffer.hlsl" ||
                              (shader.Contains("input.native_depth = 0.0") &&
                               shader.Contains("input.depth = compute_depth(0.0)") &&
                               shader.Contains("input.position = get_camera_position() + input.depth * hwRay"))) &&
                              (file!="Lighting/LightDir.hlsl" ||
                              (shader.Contains("HW_FogWater(shaded, input.depth, input.position)") &&
                               shader.Contains("input.depth > 50000.0") &&
                               shader.Contains("SkyboxColor(input.VSkybox) * frame_.Light.skyboxBrightness"))),
                              "real fog source generated: "+file+" "+why);
                        if(shader!=null) File.WriteAllText(Path.Combine(output,file.Replace('/','_')),shader);
                    }
                }
            }
        }
        {
            var rnd=new Random(41); double worst=0; bool exact=true;
            for(int i=0;i<2000;i++)
            {
                var v=new Vector3D(rnd.NextDouble()*2-1,rnd.NextDouble()*2-1,rnd.NextDouble()*2-1);
                if(v.LengthSquared()<.01) continue;
                v.Normalize(); int level=1+i%7;
                float code=HopelessWorlds.MoonLight.Pack(v,level);
                int bits=(int)code, got=bits/1048576, packed=bits-got*1048576;
                double x=(packed%1024)/1023.0*2-1, y=(packed/1024)/1023.0*2-1, z=1-Math.Abs(x)-Math.Abs(y);
                if(z<0){double ox=x;x=(1-Math.Abs(y))*(ox>=0?1:-1);y=(1-Math.Abs(ox))*(y>=0?1:-1);}
                var d=Vector3D.Normalize(new Vector3D(x,y,z));
                worst=Math.Max(worst,Math.Acos(Math.Min(1,Vector3D.Dot(v,d)))*180/Math.PI);
                exact&=bits==code && got==level;
            }
            Check(exact && worst<.25 && HopelessWorlds.MoonLight.Pack(Vector3D.Forward,0)==0,
                  "moon direction and strength survive exact float packing (worst "+worst.ToString("0.000")+" deg)");
        }
        Console.WriteLine(fails == 0 ? "LOOK PASS OK" : "LOOK PASS: " + fails + " FAILED");
        return fails == 0 ? 0 : 1;
    }
}

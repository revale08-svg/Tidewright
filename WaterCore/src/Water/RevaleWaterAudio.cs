using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using SharpDX;
using SharpDX.XAudio2;
using Sandbox;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Audio;
using VRage.Data.Audio;
using VRageMath;
using HopelessWater;

namespace Revale.WaterAudio
{
    // Uses the game's device, not an independent Windows audio player. PCM matches its
    // buffered-voice format (24 kHz mono 16 bit). No decoding/file IO in the update loop.
    internal static class WaterAudio
    {
        internal static float Gain=.65f;
        // splash0/1: light exit splashes. entry0/1: human-scale body entries (priority in the mix).
        static readonly string[] names={"underwater","ocean","shore","skim","steps0","steps1","steps2","steps3","splash0","splash1","entry0","entry1"};
        static Task<byte[][]> load;
        static DataStream[] data;
        static readonly Channel[] channels=new Channel[8]; // four beds, four bounded one-shots
        static readonly AudioModel model=new AudioModel();
        static double lastTime=-1, nextScan;
        static float nearWater,nearShore;
        static int stepSerial,shotSerial,entrySerial,exitSerial;
        static float duck=1;
        static bool fault;
        static IMyAudio engine;
        internal static void Prepare()
        {
            load=Task.Run(() => {
                var bank=new byte[names.Length][];
                for(int i=0;i<names.Length;i++)
                    using(var s=PluginAssets.Open("Revale.WaterAudio."+names[i]+".pcm",PluginAssets.AssetsKey,"audio/"+names[i]+".pcm"))
                    {
                        if(s==null || s.Length<480 || s.Length%2!=0)throw new InvalidDataException("Missing/invalid water audio: "+names[i]);
                        bank[i]=new byte[s.Length];int read=0,n;
                        while((n=s.Read(bank[i],read,bank[i].Length-read))>0)read+=n;
                        if(read!=bank[i].Length)throw new EndOfStreamException();
                    }
                return bank;
            });
        }
        sealed class Emitter : IMy3DSoundEmitter
        {
            public MyCueId SoundId {get{return default(MyCueId);}}
            public IMySourceVoice Sound {get;private set;}
            public IMySourceVoice SecondarySound {get{return null;}}
            public Vector3D SourcePosition {get{return Vector3D.Zero;}}
            public Vector3 Velocity {get{return Vector3.Zero;}}
            public float DopplerScaler {get{return 0;}}
            public float? CustomMaxDistance {get{return 0;}}
            public float? CustomVolume {get{return 0;}}
            public bool Realistic {get{return false;}}
            public bool Force3D {get{return false;}}
            public bool Plays2D {get{return true;}}
            public int SourceChannels {get;set;}
            public int LastPlayedWaveNumber {get;set;}
            public object DebugData {get;set;}
            public object SyncRoot {get{return this;}}
            public void SetSound(IMySourceVoice sound,string caller=null){Sound=sound;}
        }
        sealed class Channel
        {
            internal IMySourceVoice Owner;
            internal SourceVoice Native;
            internal float Level;
            internal bool Priority;
            internal Channel(IMyAudio audio)
            {
                Owner=audio.GetSound(new Emitter(),MySoundDimensions.D2);
                if(Owner==null)throw new InvalidOperationException("Game audio device unavailable");
                // Public property on the engine's internal MySourceVoice; verified against installed game.
                var p=Owner.GetType().GetProperty("Voice",BindingFlags.Public|BindingFlags.Instance);
                Native=p==null ? null : p.GetValue(Owner,null) as SourceVoice;
                if(Native==null){Owner.Destroy();throw new MissingMemberException("MySourceVoice.Voice");}
                HopelessWorlds.UnderwaterAudioFilter.RegisterOwnVoice(Native);
            }
            internal void Play(int clip,bool loop,float level,bool priority=false)
            {
                Priority=priority;
                Native.Stop();Native.FlushSourceBuffers();
                Native.SubmitSourceBuffer(new AudioBuffer {AudioDataPointer=data[clip].DataPointer,AudioBytes=(int)data[clip].Length,
                    Flags=BufferFlags.EndOfStream,LoopCount=loop ? AudioBuffer.LoopInfinite : 0},null);
                Level=level;Native.SetVolume(0);Native.Start();
            }
            internal void Close(){try{HopelessWorlds.UnderwaterAudioFilter.UnregisterOwnVoice(Native);}catch{}try{Owner.Destroy();}catch{} }
        }
        internal static void Stop()
        {
            for(int i=0;i<channels.Length;i++){if(channels[i]!=null)channels[i].Close();channels[i]=null;}
            if(data!=null){foreach(var d in data)if(d!=null)d.Dispose();data=null;}
            engine=null;lastTime=-1;nextScan=0;nearWater=nearShore=0;duck=1;model.Reset();
            HopelessWorlds.UnderwaterAudioFilter.Stop();
        }
        static void Start(IMyAudio audio)
        {
            if(load==null || !load.IsCompleted)return;
            var bank=load.GetAwaiter().GetResult();
            data=new DataStream[bank.Length];
            for(int i=0;i<data.Length;i++)data[i]=DataStream.Create(bank[i],true,false);
            for(int i=0;i<channels.Length;i++)channels[i]=new Channel(audio);
            for(int i=0;i<4;i++)channels[i].Play(i,true,0);
            engine=audio;Log.Line("Revale water audio: 4 crossfaded beds, 4 one-shot slots; game device, 24 kHz mono; /water audio 0..1; "+HopelessWorlds.UnderwaterAudioFilter.Status());
        }
        static void Scan(Vector3D eye)
        {
            nearWater=nearShore=0;
            // Cached lake data only. 8 directions x 3 radii, at 2 Hz; no voxel reads.
            var current=WaterBody.At(eye);
            if(current.Hit && !current.Frozen)nearWater=(float)Math.Max(0,1-Math.Abs(current.Depth)/60);
            foreach(var lake in WaterBody.All)
            {
                if(lake.Sheet==null || SeaIce.Frozen(lake.Sheet))continue;   // 2026-10-28: frozen over: no lapping
                var g=lake.Sheet.Grid;
                double altitude=Math.Abs((eye-lake.Centre).Length()-(g.R0+lake.Sheet.Level));
                if(altitude>45)continue;
                var uv=g.UV(eye-lake.Centre);
                bool center=WaterBody.Covered(lake.Sheet,uv.X,uv.Y);
                for(int ring=1;ring<=3;ring++)for(int dir=0;dir<8;dir++)
                {
                    double radius=ring*10,angle=dir*Math.PI/4;
                    bool wet=WaterBody.Covered(lake.Sheet,uv.X+Math.Cos(angle)*radius/g.Cell,uv.Y+Math.Sin(angle)*radius/g.Cell);
                    float gain=(float)((1-radius/45)*(1-altitude/45));
                    if(wet)nearWater=Math.Max(nearWater,gain);
                    if(wet!=center)nearShore=Math.Max(nearShore,gain);
                }
            }
        }
        internal static void Tick()
        {
            if(fault)return;
            try
            {
                var session=MySession.Static;var audio=MyAudio.Static;
                if(session==null || !session.Ready || MyAPIGateway.Session==null || MyAPIGateway.Session.Camera==null)
                {if(engine!=null)Stop();return;}
                if(engine!=null && (!ReferenceEquals(engine,audio) || !channels[0].Owner.IsValid))Stop();
                if(audio==null || !audio.CanPlay)return;
                if(engine==null)Start(audio);
                if(engine==null)return;
                bool pause=MySandboxGame.IsPaused || audio.GameSoundIsPaused;
                float volume=audio.Mute || pause ? 0 : Math.Max(0,Math.Min(1,audio.VolumeGame))*Gain;
                double time=session.ElapsedPlayTime.TotalSeconds;
                double dt=lastTime<0 ? 0 : time-lastTime;lastTime=time;
                if(dt<0 || dt>1){model.Reset();dt=0;}
                if(!pause)
                {
                    var eye=MyAPIGateway.Session.Camera.Position;
                    if(time>=nextScan){Scan(eye);nextScan=time+.5;}
                    var w=WaterBody.At(eye);
                    var controlled=MyAPIGateway.Session.ControlledObject;
                    var ch=controlled==null ? null : controlled.Entity as MyCharacter;
                    var feet=ch==null ? default(WaterSample) : WaterBody.At(ch.PositionComp.GetPosition());
                    bool valid=ch!=null && !ch.IsDead && ch.Physics!=null && feet.Hit;
                    Vector3D v=valid ? (Vector3D)ch.Physics.LinearVelocity : Vector3D.Zero;
                    double vertical=Vector3D.Dot(v,feet.Up),speed=(v-feet.Up*vertical).Length();
                    bool ground=valid && ch.Physics.CharacterProxy!=null && ch.Physics.CharacterProxy.Supported;
                    bool jet=valid && ch.JetpackComp!=null && ch.JetpackComp.TurnedOn;
                    model.Tick(dt,w.Hit,w.Depth,nearWater,nearShore,valid,feet.Depth,speed,vertical,ground,jet);
                    // A pressurised room is air. The underwater bed would otherwise keep playing at the sea's depth.
                    bool dry=HopelessWorlds.DryRoom.Inside(eye);
                    if(dry) model.Underwater=0;
                    HopelessWorlds.UnderwaterAudioFilter.Report(0,w.Hit && w.Depth>0 && !dry,w.Depth,dt,false);
                    channels[0].Level=model.Underwater*.65f;channels[1].Level=model.Ocean;
                    channels[2].Level=model.Shore;channels[3].Level=model.Skim;
                    if(model.Step)Shot(4+(stepSerial++%4),.6f);
                    if(model.Splash)
                    {
                        if(model.SplashEntry)Shot(10+(entrySerial++%2),model.SplashGain,true);
                        else Shot(8+(exitSerial++%2),model.SplashGain,false);
                    }
                }
                else
                {
                    HopelessWorlds.UnderwaterAudioFilter.Report(0,false,0,0,true);
                }
                float priority=0,other=0;
                for(int i=0;i<channels.Length;i++)
                {
                    if(i>=4 && channels[i].Native.State.BuffersQueued==0){channels[i].Level=0;channels[i].Priority=false;}
                    if(channels[i].Priority)priority+=channels[i].Level;else other+=channels[i].Level;
                }
                // Body entries keep their level; beds, steps and exits share the rest (summed gain <= 1).
                float priorityScale,target=AudioModel.OtherScale(priority,other,out priorityScale);
                duck=AudioModel.Duck(duck,target,pause ? 0 : dt);
                foreach(var c in channels)
                {
                    c.Native.SetVolume(c.Level*volume*(c.Priority ? priorityScale : duck));
                    if(pause)c.Native.Stop();else c.Native.Start();
                }
            }
            catch(Exception ex){Stop();fault=true;Log.Line("Revale water audio disabled for this run: "+ex);}
        }
        static void Shot(int clip,float level,bool priority=false){channels[4+(shotSerial++%4)].Play(clip,false,level,priority);}
    }
}

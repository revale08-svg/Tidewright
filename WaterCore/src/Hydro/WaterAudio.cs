// THE WATER'S SOUND (0.10.0): Revale's water audio (Hopeless Water visual8/9, 2026-10-18), ported to Hydro's water.
// Four crossfaded beds (under water, open water, shore, jetpack skim) and four one-shot slots (wading steps, exit
// splashes, body-entry splashes), through the GAME's own audio device (its 24 kHz mono buffered voices), honouring
// mute, game volume and pause; AudioModel.cs is the policy. Clips and their licences: assets/audio/CREDITS.md.
// Hydro's changes: the water is read from Hydro's columns (HydroSession.WaterAt) instead of Hopeless Water's lake
// sheets -- open water and shore are 24 probes (8 directions x 10/20/30 m) in the water's own horizontal frame,
// twice a second, the same rings and gains as Revale's; the clips are embedded as HopelessHydro.audio.<name>.pcm.
// Only Hydro's simulated region is heard: the far sea (FarWater) is drawn, not simulated, and makes no sound.
//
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
using HopelessWorlds;

namespace HopelessHydro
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
        internal static string Fault;
        internal static string Status()
        {
            if(Fault!=null)return "water audio OFF ("+Fault+"); "+UnderwaterAudioFilter.Status();
            if(engine==null)return "water audio: "+(load==null ? "not prepared" : !load.IsCompleted ? "loading clips" : load.IsFaulted ? "clips failed to load: "+load.Exception.GetBaseException().Message : "waiting for the game's audio device")+"; "+UnderwaterAudioFilter.Status();
            return "water audio: volume "+Gain.ToString("0.00")+"; beds under/open/shore/skim "+model.Underwater.ToString("0.00")+"/"+model.Ocean.ToString("0.00")+"/"+model.Shore.ToString("0.00")+"/"+model.Skim.ToString("0.00")+" (near water "+nearWater.ToString("0.00")+", shore "+nearShore.ToString("0.00")+", "+Scans+" scans); steps "+stepSerial+", entries "+entrySerial+", exits "+exitSerial+"; "+UnderwaterAudioFilter.Status();
        }
        static IMyAudio engine;
        internal static void Prepare()
        {
            load=Task.Run(() => {
                var bank=new byte[names.Length][];
                for(int i=0;i<names.Length;i++)
                    using(var s=HopelessWorlds.WLog.Open("HopelessHydro.audio."+names[i]+".pcm"))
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
                UnderwaterAudioFilter.RegisterOwnVoice(Native);
            }
            internal void Play(int clip,bool loop,float level,bool priority=false)
            {
                Priority=priority;
                Native.Stop();Native.FlushSourceBuffers();
                Native.SubmitSourceBuffer(new AudioBuffer {AudioDataPointer=data[clip].DataPointer,AudioBytes=(int)data[clip].Length,
                    Flags=BufferFlags.EndOfStream,LoopCount=loop ? AudioBuffer.LoopInfinite : 0},null);
                Level=level;Native.SetVolume(0);Native.Start();
            }
            internal void Close(){try{UnderwaterAudioFilter.UnregisterOwnVoice(Native);}catch{}try{Owner.Destroy();}catch{} }
        }
        internal static void Stop()
        {
            for(int i=0;i<channels.Length;i++){if(channels[i]!=null)channels[i].Close();channels[i]=null;}
            if(data!=null){foreach(var d in data)if(d!=null)d.Dispose();data=null;}
            engine=null;lastTime=-1;nextScan=0;nearWater=nearShore=0;duck=1;model.Reset();
            UnderwaterAudioFilter.Stop();
        }
        static void Start(IMyAudio audio)
        {
            if(load==null || !load.IsCompleted)return;
            var bank=load.GetAwaiter().GetResult();
            data=new DataStream[bank.Length];
            for(int i=0;i<data.Length;i++)data[i]=DataStream.Create(bank[i],true,false);
            for(int i=0;i<channels.Length;i++)channels[i]=new Channel(audio);
            for(int i=0;i<4;i++)channels[i].Play(i,true,0);
            engine=audio;Log.Line("water audio (Revale's): 4 crossfaded beds, 4 one-shot slots; the game's device, 24 kHz mono; "+Brand.Command+" audio 0..1");
        }
        internal static void Scan(Vector3D eye)
        {
            nearWater=nearShore=0;
            // Hydro's columns only (no voxel reads): the eye's own, then 8 directions x 3 radii in the water's
            // horizontal frame, at 2 Hz. Revale's rings and gains: gain = (1 - radius/45)(1 - height over the water/45);
            // a wet probe counts for open water, a probe that differs from the eye's own column for the shore.
            var R=HydroSession.Region; if(R==null)return;
            var current=HydroSession.WaterAt(eye);
            bool center=current.Hit;
            if(center)nearWater=(float)Math.Max(0,1-Math.Abs(current.Depth)/60);
            Vector3 up=(Vector3)(center ? current.Up : R.Up), t1, t2; Look.Frame(up,out t1,out t2);
            for(int ring=1;ring<=3;ring++)for(int dir=0;dir<8;dir++)
            {
                double radius=ring*10,angle=dir*Math.PI/4;
                var p=eye+((Vector3D)t1*Math.Cos(angle)+(Vector3D)t2*Math.Sin(angle))*radius;
                var s=HydroSession.WaterAt(p);
                bool wet=s.Hit;
                double altitude=center ? Math.Abs(current.Depth) : wet ? Math.Abs(s.DepthOf(eye)) : double.NaN;
                if(double.IsNaN(altitude) || altitude>45)continue;
                float gain=(float)((1-radius/45)*(1-altitude/45));
                if(wet)nearWater=Math.Max(nearWater,gain);
                if(wet!=center)nearShore=Math.Max(nearShore,gain);
            }
            Scans++;
        }
        internal static long Scans;
        internal static float NearWater { get { return nearWater; } }
        internal static float NearShore { get { return nearShore; } }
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
                    var w=HydroSession.WaterAt(eye);
                    var controlled=MyAPIGateway.Session.ControlledObject;
                    var ch=controlled==null ? null : controlled.Entity as MyCharacter;
                    var feet=ch==null ? default(HydroSession.Sample) : HydroSession.WaterAt(ch.PositionComp.GetPosition());
                    bool valid=ch!=null && !ch.IsDead && ch.Physics!=null && feet.Hit;
                    Vector3D v=valid ? (Vector3D)ch.Physics.LinearVelocity : Vector3D.Zero;
                    double vertical=Vector3D.Dot(v,feet.Up),speed=(v-feet.Up*vertical).Length();
                    bool ground=valid && ch.Physics.CharacterProxy!=null && ch.Physics.CharacterProxy.Supported;
                    bool jet=valid && ch.JetpackComp!=null && ch.JetpackComp.TurnedOn;
                    model.Tick(dt,w.Hit,w.Depth,nearWater,nearShore,valid,feet.Depth,speed,vertical,ground,jet);
                    // A pressurised room is air. The underwater bed would otherwise keep playing at the sea's depth.
                    bool dry=HopelessWorlds.DryRoom.Inside(eye);
                    if(dry) model.Underwater=0;
                    UnderwaterAudioFilter.Report(1,w.Hit && w.Depth>0 && !dry,w.Depth,dt,false);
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
                    UnderwaterAudioFilter.Report(1,false,0,0,true);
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
            catch(Exception ex){Stop();fault=true;Fault=ex.Message;Log.Line("water audio OFF for this run: "+ex);}
        }
        static void Shot(int clip,float level,bool priority=false){channels[4+(shotSerial++%4)].Play(clip,false,level,priority);}
    }
}

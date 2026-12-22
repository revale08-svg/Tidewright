// 0.10.0: Revale's water-audio policy (Hopeless Water visual8/9, 2026-10-18), ported unchanged but for the namespace.
//
using System;

namespace HopelessHydro
{
    // Pure event/gain policy. Distances and state are sampled by the game thread.
    internal sealed class AudioModel
    {
        internal float Underwater, Ocean, Shore, Skim;
        internal bool Step, Splash;
        // Entry: dry -> wet (the body splash). Exit: wet -> dry (the lighter clips).
        internal bool SplashEntry;
        internal float SplashGain;
        bool primed, wet;
        double stride, cooldown;
        internal void Reset() { primed=false; wet=false; stride=cooldown=0; Underwater=Ocean=Shore=Skim=0; }
        static float Clamp(double x) { return (float)Math.Max(0,Math.Min(1,x)); }
        internal void Tick(double dt, bool cameraWet, double cameraDepth, float nearWater, float nearShore,
                           bool characterValid, double feetDepth, double horizontalSpeed, double verticalSpeed, bool grounded, bool jetpack)
        {
            dt=Math.Max(0,Math.Min(.1,dt)); Step=Splash=false;
            float blend=Clamp(1-Math.Exp(-dt*4));
            float submerged=cameraWet ? Clamp((cameraDepth+.03)/.3) : 0;
            Underwater+=(submerged-Underwater)*blend;
            Ocean+=(nearWater*(1-submerged)*.30f-Ocean)*blend;
            Shore+=(nearShore*(1-submerged)*.65f-Shore)*blend;
            bool contact=characterValid && feetDepth>-.12 && feetDepth<1.7;
            float skim=contact && jetpack ? Clamp((horizontalSpeed-2)/14)*(.85f-.6f*submerged) : 0;
            Skim+=(skim-Skim)*blend;
            cooldown=Math.Max(0,cooldown-dt);
            if(!characterValid) { primed=false;stride=0;return; }
            // Hysteresis prevents wave jitter at the feet from repeatedly splashing.
            bool nextWet=feetDepth>(wet ? -.12 : .12);
            if(primed && nextWet!=wet && Math.Abs(verticalSpeed)>1.5 && cooldown<=0)
            {
                Splash=true;SplashEntry=nextWet;cooldown=.55;
                // A body entering water is never a pebble: even a slow step-off starts at half level.
                // Exits keep the original velocity-proportional, lighter policy.
                SplashGain=nextWet ? .5f+.5f*Clamp((Math.Abs(verticalSpeed)-1.5)/9) : Clamp(Math.Abs(verticalSpeed)/12)*.8f;
            }
            wet=nextWet;primed=true;
            if(grounded && !jetpack && feetDepth>.025 && feetDepth<1.1 && horizontalSpeed>.25)
            { stride+=horizontalSpeed*dt; if(stride>=1.25) {Step=true;stride%=1.25;} }
            else stride=0;
        }

        // Priority mix. Priority one-shots (body entries) keep their level; everything else shares what
        // is left of the summed-gain budget of 1. Returns the target scale for non-priority channels.
        // With no priority sound playing this is exactly the previous 1/max(1,sum) policy.
        internal static float OtherScale(float priority, float other, out float priorityScale)
        {
            priorityScale=1/Math.Max(1,priority);
            float room=Math.Max(0,1-priority*priorityScale);
            return other>room ? room/other : 1;
        }
        // Ducks immediately, releases smoothly so beds do not jump back when a long splash tail ends.
        // Never above the target, so the summed-gain budget still holds every frame.
        internal static float Duck(float current, float target, double dt)
        {
            if(target<=current) return target;
            return current+(target-current)*Clamp(1-Math.Exp(-Math.Max(0,dt)*3));
        }
    }
}

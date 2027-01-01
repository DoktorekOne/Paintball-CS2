using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace Paintball;

// Native sound on the original projectile, after the collision has finished.
// Paintball: allow two server ticks for the final origin/render state to propagate.
// This is an experiment, not a guarantee of client snapshot delivery.
internal sealed class ImpactAudio
{
    private readonly string[] Events;
    private const int MaxSources=64, SettleTicks=2, MaxDiagnosticSamples=4;
    private const float HoldSeconds=2f;
    private readonly Settings cfg;
    private readonly ILogger log;
    private readonly Action<uint> cleanup;
    private readonly record struct Pending(uint Handle,int Selection,Vector3 Position,int ContactTick);
    private readonly Queue<Pending> pending=new(MaxSources);
    private readonly Queue<(uint Handle,float Expires)> retired=new(MaxSources);
    private bool failed,limitLogged,originWarningLogged;
    private int diagnosticSamples;
    internal ImpactAudio(Settings cfg,ILogger log,Action<uint> cleanup)
    { this.cfg=cfg;this.log=log;this.cleanup=cleanup; Events=new[]{cfg.AudioPrefix+".Impact1",cfg.AudioPrefix+".Impact2",cfg.AudioPrefix+".Impact3",cfg.AudioPrefix+".Impact4"}; }
    internal int Select() => cfg.ImpactSoundEnabled && cfg.ImpactSoundVolume>0f && !failed ? Random.Shared.Next(Events.Length) : -1;
    internal void NewMap() { pending.Clear();retired.Clear();failed=limitLogged=originWarningLogged=false;diagnosticSamples=0; }
    internal void Clear()
    {
        while(pending.TryDequeue(out var waiting))Remove(waiting.Handle);
        while(retired.TryDequeue(out var item))Remove(item.Handle);
    }
    internal void Pulse()
    {
        if(retired.Count==0&&pending.Count==0)return;
        float now=Server.CurrentTime;
        while(retired.TryPeek(out var item) && now>=item.Expires)
        { retired.Dequeue();Remove(item.Handle); }
        if(pending.Count==0)return;
        int tick=Server.TickCount;
        while(pending.TryPeek(out var waiting) && unchecked(tick-waiting.ContactTick)>=SettleTicks)
        {
            pending.Dequeue();
            if(failed){Remove(waiting.Handle);continue;}
            // Resolve the serial-bearing handle again, never trust an old wrapper.
            try
            {
                var source=new CHandle<CDynamicProp>(waiting.Handle).Value;
                if(source is not {IsValid:true} || source.EntityHandle.Raw!=waiting.Handle)
                { Remove(waiting.Handle);continue; }
                if(source.AbsOrigin is not {} actual || !float.IsFinite(actual.X)||!float.IsFinite(actual.Y)||!float.IsFinite(actual.Z)||
                   Vector3.DistanceSquared(new Vector3(actual.X,actual.Y,actual.Z),waiting.Position)>1f)
                {
                    if(!originWarningLogged){originWarningLogged=true;log.LogWarning("Paintball: impact source no longer at contact; audio skipped, no shooter fallback");}
                    Remove(waiting.Handle);continue;
                }
                if(source.ActualMoveType!=MoveType_t.MOVETYPE_NONE || !BallModelVisual.HasImpactRenderState(source))
                { Remove(waiting.Handle);continue; }
                // Copy engine coordinates before calling the native sound system.
                Vector3 origin=new(actual.X,actual.Y,actual.Z);
                uint index=source.Index;
                retired.Enqueue((waiting.Handle,now+HoldSeconds));
                // Queue first so a synchronous round/map cleanup owns the source.
                try
                {
                    uint guid=source.EmitSound(Events[waiting.Selection],volume:cfg.ImpactSoundVolume);
                    if(diagnosticSamples<MaxDiagnosticSamples)
                    {
                        diagnosticSamples++;
                        log.LogInformation("Paintball: impact native ball source; event={Sound}, entity={Handle}, index={Index}, contact=({X:F1},{Y:F1},{Z:F1}), emitter=({EX:F1},{EY:F1},{EZ:F1}), delay_ticks={Delay}, guid={Guid}; client origin and audibility not verified",Events[waiting.Selection],waiting.Handle,index,waiting.Position.X,waiting.Position.Y,waiting.Position.Z,origin.X,origin.Y,origin.Z,unchecked(tick-waiting.ContactTick),guid);
                    }
                }
                catch(Exception e)
                {
                    failed=true;
                    log.LogWarning(e,"Paintball: native impact emission failed; further impact audio disabled until next map; source remains queued for cleanup");
                }
            }
            catch(Exception e)
            {
                failed=true;
                Remove(waiting.Handle);
                log.LogWarning(e,"Paintball: impact source verification failed; audio disabled until next map");
            }
        }
    }
    private void Remove(uint raw) => cleanup(raw);
    // Transfer ownership only after the native projectile has stopped and its
    // render state is transparent. The caller still handles damage/paint now.
    internal bool TryRetire(CDynamicProp source,uint handle,int selection,Vector3 position)
    {
        if(!cfg.ImpactSoundEnabled||cfg.ImpactSoundVolume<=0f||failed||selection<0||selection>=Events.Length||
           !PaintVisualGeometry.Finite(position)||!source.IsValid||source.EntityHandle.Raw!=handle)return false;
        if(pending.Count+retired.Count>=MaxSources)
        {
            if(!limitLogged){limitLogged=true;log.LogWarning("Paintball: impact sound source budget reached; excess audio skipped, gameplay unchanged");}
            return false;
        }
        try
        {
            BallModelVisual.FreezeForImpactAudio(source,position);
            if(!source.IsValid||source.EntityHandle.Raw!=handle)return false;
            pending.Enqueue(new Pending(handle,selection,position,Server.TickCount));
            return true;
        }
        catch(Exception e)
        {
            failed=true;
            log.LogWarning(e,"Paintball: could not safely retire ball as sound source; normal projectile cleanup will run; impact audio disabled until next map");
            return false;
        }
    }
}

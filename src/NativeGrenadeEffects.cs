using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.UserMessages;
using Microsoft.Extensions.Logging;

namespace Paintball;

public sealed partial class PaintballPlugin
{
    // Experimental: use the native HE event and the existing post-entity-think
    // callback. No new tick listener, no raw resource-handle writes, no damage hooks.
    private readonly HashSet<uint> nativeGrenadePending = new();
    private bool grenadeFxFailed, grenadeSoundFailed;
    private int grenadeFxReports, grenadeSoundReports;
    private bool NativeGrenadeEffectsActive => ready && live && !mapEnding &&
        cfg.GrenadePaintEnabled && cfg.GrenadeSuppressNativeEffects;

    private void ResetNativeGrenadeEffects()
    {
        nativeGrenadePending.Clear();
        grenadeFxFailed=grenadeSoundFailed=false;
        grenadeFxReports=grenadeSoundReports=0;
    }

    private static CBaseCSGrenadeProjectile? ResolveNativeHe(int index)
    {
        if(index<=0 || index>=32768)return null;
        var entity=Utilities.GetEntityFromIndex<CBaseEntity>(index);
        return entity is {IsValid:true} && entity.DesignerName=="hegrenade_projectile"
            ? new CBaseCSGrenadeProjectile(entity.Handle) : null;
    }

    private HookResult OnNativeGrenadeDetonation(EventHegrenadeDetonate ev, GameEventInfo info)
    {
        if(!NativeGrenadeEffectsActive || grenadeFxFailed)return HookResult.Continue;
        try
        {
            var he=ResolveNativeHe(ev.Entityid);
            if(he is {IsValid:true} && nativeGrenadePending.Count<64)
                nativeGrenadePending.Add(he.EntityHandle.Raw);
            else if(grenadeFxReports++<8)
                Logger.LogInformation("Paintball HE FX: no live projectile or queue full; index={Index}",ev.Entityid);
        }
        catch(Exception e)
        {
            grenadeFxFailed=true;
            nativeGrenadePending.Clear();
            Logger.LogWarning(e,"Paintball HE FX: experimental visual filter disabled until next map");
        }
        // Never block the engine event: native damage and other server plugins retain it.
        return HookResult.Continue;
    }

    private void ProcessNativeGrenadeEffects()
    {
        if(nativeGrenadePending.Count==0)return;
        if(!NativeGrenadeEffectsActive || grenadeFxFailed) { nativeGrenadePending.Clear(); return; }
        try
        {
            foreach(uint raw in nativeGrenadePending)
            {
                var he=new CHandle<CBaseCSGrenadeProjectile>(raw).Value;
                if(he is not {IsValid:true} || he.DesignerName!="hegrenade_projectile")continue;
                int previous=he.ExplodeEffectTickBegin;
                if(previous>0)
                {
                    he.ExplodeEffectTickBegin=0;
                    Utilities.SetStateChanged(he,"CBaseCSGrenadeProjectile","m_nExplodeEffectTickBegin");
                }
                if(grenadeFxReports++<8)
                    Logger.LogInformation("Paintball HE FX: entity={Index} previous_tick={Previous} current_tick={Current}; client effect unverified",he.Index,previous,he.ExplodeEffectTickBegin);
            }
        }
        catch(Exception e)
        {
            grenadeFxFailed=true;
            Logger.LogWarning(e,"Paintball HE FX: experimental visual filter disabled until next map");
        }
        finally { nativeGrenadePending.Clear(); }
    }

    private HookResult FilterNativeGrenadeSound(UserMessage message)
    {
        if(!NativeGrenadeEffectsActive || grenadeSoundFailed)return HookResult.Continue;
        try
        {
            if(message.Id!=NativeFireEffects.SoundMessageId || message.Type!="CMsgSosStartSoundEvent" ||
               !message.HasField("source_entity_index") || !message.HasField("soundevent_hash"))return HookResult.Continue;
            var he=ResolveNativeHe(message.ReadInt("source_entity_index"));
            if(he is not {IsValid:true})return HookResult.Continue;
            // Fail open for unconfirmed sources and normal throw/bounce sounds.
            // Only a live HE already in its detonation state qualifies.
            bool detonating=he.DetonationRecorded || he.ExplodeEffectTickBegin>0 || nativeGrenadePending.Contains(he.EntityHandle.Raw);
            uint hash=message.ReadUInt("soundevent_hash");
            if(detonating && grenadeSoundReports<16)
            {
                grenadeSoundReports++;
                Logger.LogInformation("Paintball HE sound: native detonation blocked; hash=0x{Hash:X8} entity={Index}",hash,he.Index);
            }
            return detonating ? HookResult.Stop : HookResult.Continue;
        }
        catch(Exception e)
        {
            grenadeSoundFailed=true;
            Logger.LogWarning(e,"Paintball HE sound: experimental filter disabled until next map");
            return HookResult.Continue;
        }
    }
}

using System.Numerics;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace Paintball;

public sealed partial class PaintballPlugin
{
    // HF3: player-only HE blast filter, on the already registered player pre-damage
    // listener. No new damage calls, timers, native writes to health, or entity scans.
    private const float PaintGrenadeRadiusScale=0.8f;
    private const float PaintGrenadeDamageHp=100f;
    private const float DefaultHeRadius=350f;
    private bool grenadeDamageLogged,grenadeDamageWarning,grenadeRadiusFallbackLogged;

    private bool TryFilterPaintGrenadeDamage(CCSPlayerPawn pawn,CTakeDamageInfo info,out HookResult result)
    {
        result=HookResult.Continue;
        if(!ready || !live || mapEnding || !cfg.GrenadePaintEnabled)return false;
        if((info.BitsDamageType&DamageTypes_t.DMG_BLAST)==0)return false;
        try
        {
            var inflictor=info.Inflictor.Value;
            if(inflictor is not {IsValid:true} || inflictor.DesignerName!="hegrenade_projectile")return false;
            if(pawn is not {IsValid:true} || pawn.Health<=0)return false;
            var he=new CBaseCSGrenadeProjectile(inflictor.Handle);
            if(he.AbsOrigin is not {} grenadeOrigin || pawn.AbsOrigin is not {} playerOrigin)
                throw new InvalidOperationException("HE or player origin unavailable");
            // Measure 3D distance to the centre of the player's current collision hull.
            // The engine still decides whether the blast can reach the player at all.
            var bounds=pawn.Collision;
            Vector3 center=To3(playerOrigin)+(To3(bounds.Mins)+To3(bounds.Maxs))*0.5f;
            Vector3 origin=To3(grenadeOrigin);
            if(!PaintVisualGeometry.Finite(center)||!PaintVisualGeometry.Finite(origin))
                throw new InvalidOperationException("Invalid HE or player position");
            float nativeRadius=he.DmgRadius;
            if(!float.IsFinite(nativeRadius)||nativeRadius<=0f)
            {
                // Some engine builds may not expose a populated radius on the projectile.
                nativeRadius=DefaultHeRadius;
                if(!grenadeRadiusFallbackLogged)
                {
                    grenadeRadiusFallbackLogged=true;
                    Logger.LogWarning("Paintball HE: invalid native radius; using fallback 350 units (verify live)");
                }
            }
            float radius=nativeRadius*PaintGrenadeRadiusScale;
            float distanceSquared=Vector3.DistanceSquared(origin,center);
            if(!float.IsFinite(distanceSquared))throw new InvalidOperationException("Invalid HE distance");
            if(!grenadeDamageLogged)
            {
                grenadeDamageLogged=true;
                Logger.LogInformation("Paintball HE player damage: native radius={NativeRadius}, effective radius={Radius}, requested damage={Damage}; native eligibility and team rules retained",nativeRadius,radius,PaintGrenadeDamageHp);
            }
            if(distanceSquared>radius*radius)
            {
                result=HookResult.Handled;
                return true;
            }
            // Do not turn a native zero-damage record (e.g. immunity) into a hit.
            if(!float.IsFinite(info.Damage)||info.Damage<=0f)return true;
            // Use existing public CSS schema members, already used for marker damage.
            // Preserve inflictor, attacker and native blast damage type for attribution.
            info.DamageFlags|=TakeDamageFlags_t.DFLAG_IGNORE_ARMOR;
            info.Damage=PaintGrenadeDamageHp;
            info.OriginalDamage=PaintGrenadeDamageHp;
            return true;
        }
        catch(Exception e)
        {
            if(!grenadeDamageWarning)
            {
                grenadeDamageWarning=true;
                Logger.LogWarning(e,"Paintball HE player damage: filter failed; native damage retained where possible");
            }
            return false;
        }
    }
}

using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Utils;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Paintball;

// A real native damage record from the engine constructor, one engine damage
// call, paired destruction. No point_hurt, no manual HP or fabricated events.
internal sealed class NativeHit
{
    private NativeDamageAbi? abi;
    private Pending? pending;
    private nint ownMapInfo;
    private bool hasResult, callback, suppressed;
    private int hpBefore, hpAfter;
    public bool HasResult=>hasResult;
    public string ConfirmedRoute=> $"TakeDamageOld; callback={callback}; hp={hpBefore}->{hpAfter}; suppressed={suppressed}";
    private sealed class Pending
    {
        public required nint Info;
        public required uint Victim, Attacker, Weapon;
        public required byte AttackerTeam, VictimTeam;
        public bool Seen, Rejected;
    }
    public void Prepare()=>abi ??= NativeDamageAbi.Resolve();
    internal readonly record struct MapDamageResult(int Before,int? After,bool Suppressed)
    {
        // Null means the serial-bearing target no longer resolves after damage.
        public bool GoneOrBroken => After is null || After<=0;
    }
    internal static bool IsMapDamageClass(string name) => name is
        "func_breakable" or "func_breakable_surf" or "prop_dynamic" or "prop_dynamic_override" or
        "dynamic_prop" or "prop_physics" or "prop_physics_override" or "prop_physics_multiplayer" or "breakable_prop";
    internal MapDamageResult? ApplyMapObject(uint targetHandle,string designer,CCSPlayerPawn shooter,uint weapon,int damage,Vector3 position,Vector3 velocity)
    {
        if(!IsMapDamageClass(designer))return null;
        var target=new CHandle<CBaseEntity>(targetHandle).Value;
        if(target is not {IsValid:true} || target.EntityHandle.Raw!=targetHandle || target.DesignerName!=designer ||
            !target.TakesDamage || target.Health<=0 || !shooter.IsValid || shooter.TeamNum is not (2 or 3))return null;
        if(pending!=null||ownMapInfo!=0)throw new InvalidOperationException("Paintball nested map damage");
        if(!PaintVisualGeometry.Finite(velocity)||velocity.LengthSquared()<1f)return null;
        return ApplyCore(target,shooter,weapon,damage,position,false,Vector3.Normalize(velocity));
    }
    public bool Apply(CCSPlayerPawn victim,CCSPlayerPawn shooter,uint weapon,int damage,Vector3 position,bool friendlyFire)
    {
        hasResult=false;
        if(pending!=null||ownMapInfo!=0)throw new InvalidOperationException("Paintball nested paintball damage");
        if(!victim.IsValid||!shooter.IsValid||victim.Health<=0||!victim.TakesDamage||victim.GunGameImmunity)return false;
        if(victim.EntityHandle.Raw==shooter.EntityHandle.Raw||victim.TeamNum is not (2 or 3)||shooter.TeamNum is not (2 or 3)||
            (!friendlyFire&&victim.TeamNum==shooter.TeamNum))return false;
        var outcome=ApplyCore(victim,shooter,weapon,damage,position,true);
        return outcome is {} o && o.After is int after && after>=0 && after<o.Before;
    }
    private MapDamageResult? ApplyCore(CBaseEntity victim,CCSPlayerPawn shooter,uint weapon,int damage,Vector3 position,bool player,Vector3 direction=default)
    {
        var ability=new CHandle<CBaseEntity>(weapon).Value;
        // Never attribute a shot to a recycled/missing weapon.
        if(ability is not {IsValid:true}||ability.EntityHandle.Raw!=weapon)return null;
        if(!PaintVisualGeometry.Finite(position)||damage<=0)return null;
        var a=abi??throw new InvalidOperationException("Paintball native damage not prepared");
        int before=victim.Health;
        uint targetHandle=victim.EntityHandle.Raw;
        nint infoPtr=0,resultPtr=0,forceVector=0,positionVector=0;
        bool infoBuilt=false,resultBuilt=false;
        try
        {
            infoPtr=NativeDamageAbi.Allocate(a.Info);
            resultPtr=NativeDamageAbi.Allocate(a.Result);
            // Only map-object hits receive a nonzero, bounded impulse. The
            // magnitude is a paintball tuning value, not a reverse-engineered MP7 force.
            Vector3 force=player?Vector3.Zero:direction*Math.Clamp(damage*10f,10f,1000f);
            forceVector=Marshal.AllocHGlobal(12);
            WriteVector(forceVector,force);
            if(!player)
            {
                positionVector=Marshal.AllocHGlobal(12);
                WriteVector(positionVector,position);
            }
            a.Constructor(infoPtr,shooter.Handle,shooter.Handle,ability.Handle,forceVector,player?forceVector:positionVector,damage,(int)(player?DamageTypes_t.DMG_GENERIC:DamageTypes_t.DMG_BULLET),0,0);
            infoBuilt=true;
            var info=new CTakeDamageInfo(infoPtr);
            if(info.Attacker.Raw!=shooter.EntityHandle.Raw||info.Inflictor.Raw!=shooter.EntityHandle.Raw||info.Ability.Raw!=weapon||info.Damage!=damage)
                throw new InvalidOperationException("Paintball native constructor attribution mismatch; no damage performed");
            info.OriginalDamage=damage;
            if(player)
            {
                info.DamageFlags|=TakeDamageFlags_t.DFLAG_IGNORE_ARMOR|TakeDamageFlags_t.DFLAG_SUPPRESS_PHYSICS_FORCE;
                info.ShouldBleed=false;info.ShouldSpark=false;
            }
            else
            {
                // Public CSS schema members: no guessed offsets. Preserve the
                // native bullet damage type, filters and target health.
                info.DamageForce.X=force.X;info.DamageForce.Y=force.Y;info.DamageForce.Z=force.Z;
                info.DamageDirection.X=direction.X;info.DamageDirection.Y=direction.Y;info.DamageDirection.Z=direction.Z;
            }
            // Map props retain the native bullet damage type, material effects,
            // damage flags, health thresholds and any map-defined damage filters.
            info.DamagePosition.X=position.X;info.DamagePosition.Y=position.Y;info.DamagePosition.Z=position.Z;
            NativeDamageAbi.Construct(a.Result,resultPtr); resultBuilt=true;
            a.InitResult(resultPtr,infoPtr,damage);
            var result=new CTakeDamageResult(resultPtr);
            Pending? hit=null;
            if(player)
            {
                hit=new Pending{Info=infoPtr,Victim=targetHandle,Attacker=shooter.EntityHandle.Raw,
                    Weapon=weapon,AttackerTeam=shooter.TeamNum,VictimTeam=victim.TeamNum};
                pending=hit;
            }
            // Do not register map-object records as authorized player hits.
            if(!player)ownMapInfo=infoPtr;
#pragma warning disable CS0618
            VirtualFunctions.CBaseEntity_TakeDamageOldFunc.Invoke(victim,info,result);
#pragma warning restore CS0618
            bool wasSuppressed=a.Suppressed(resultPtr);
            if(hit!=null)
            {
                int after=victim.IsValid && victim.EntityHandle.Raw==hit.Victim?victim.Health:-1;
                callback=hit.Seen; hpBefore=before; hpAfter=after; suppressed=wasSuppressed; hasResult=true;
                if(hit.Rejected)throw new InvalidOperationException("Paintball unexpected native damage attribution; no retry");
                return new MapDamageResult(before,after,wasSuppressed);
            }
            // The prop may have been destroyed synchronously. Resolve its original
            // serial-bearing handle anew instead of dereferencing the old wrapper.
            var remaining=new CHandle<CBaseEntity>(targetHandle).Value;
            int? remainingHp=remaining is {IsValid:true} && remaining.EntityHandle.Raw==targetHandle
                ? remaining.Health : null;
            return new MapDamageResult(before,remainingHp,wasSuppressed);
        }
        finally
        {
            pending=null;ownMapInfo=0;
            try { if(resultBuilt)NativeDamageAbi.Destroy(a.Result,resultPtr); }
            finally
            {
                try { if(infoBuilt)NativeDamageAbi.Destroy(a.Info,infoPtr); }
                finally
                {
                    if(resultPtr!=0)Marshal.FreeHGlobal(resultPtr);
                    if(infoPtr!=0)Marshal.FreeHGlobal(infoPtr);
                    if(positionVector!=0)Marshal.FreeHGlobal(positionVector);
                    if(forceVector!=0)Marshal.FreeHGlobal(forceVector);
                }
            }
        }
    }
    private static void WriteVector(nint p,Vector3 v)
    {
        Marshal.WriteInt32(p,0,BitConverter.SingleToInt32Bits(v.X));
        Marshal.WriteInt32(p,4,BitConverter.SingleToInt32Bits(v.Y));
        Marshal.WriteInt32(p,8,BitConverter.SingleToInt32Bits(v.Z));
    }
    public bool IsOwnMapDamage(CTakeDamageInfo info)=>ownMapInfo!=0 && ownMapInfo==info.Handle;
    public bool IsOwnDamage(CTakeDamageInfo info)=>pending is {} hit && hit.Info==info.Handle;
    public HookResult OnDamage(CCSPlayerPawn pawn,CTakeDamageInfo info)
    {
        if(pending is not {} hit)return HookResult.Continue;
        var shooter=new CHandle<CCSPlayerPawn>(hit.Attacker).Value;
        if(hit.Seen||pawn.EntityHandle.Raw!=hit.Victim||info.Attacker.Raw!=hit.Attacker||
            info.Inflictor.Raw!=hit.Attacker||info.Ability.Raw!=hit.Weapon||shooter is not {IsValid:true}||
            shooter.TeamNum!=hit.AttackerTeam||pawn.TeamNum!=hit.VictimTeam)
        {hit.Rejected=true;return HookResult.Handled;}
        hit.Seen=true;
        return HookResult.Continue;
    }
    public void ForgetMap()=>hasResult=false;
}

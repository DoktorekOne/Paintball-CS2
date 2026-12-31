using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace Paintball;

// Own only the primary attack gate while the marker has ammunition and is
// not reloading. Empty magazines, eligible manual reload requests and native
// reloads belong to the engine. A request never changes player input.
// Never write the reserve, reload flags, secondary timer or animation state.
internal sealed class MarkerAttackGate
{
    internal sealed class State
    {
        public int NativeReadyTick;
        public int? AppliedTick;
        public double NextShotTick;
        public bool ManualYield;
    }
    private readonly Dictionary<uint,State> states=new();
    private const int HoldTicks=512, RefreshTicks=128;
    // Only yielded weapons, never all players or entities. Reuse scratch storage.
    private readonly HashSet<uint> yielded=new();
    private readonly List<uint> rearmScratch=new();

    public State Hold(CCSWeaponBase weapon,int now,bool yieldForManualReload=false)
    {
        uint handle=weapon.EntityHandle.Raw;
        int observed=weapon.NextPrimaryAttackTick;
        if(!states.TryGetValue(handle,out var state))
        {
            state=new State {NativeReadyTick=observed};
            states.Add(handle,state);
        }
        // If the engine replaced our timer, it owns the current value again.
        if(state.AppliedTick!=observed)
        {
            state.NativeReadyTick=observed;
            state.AppliedTick=null;
        }
        state.ManualYield=yieldForManualReload;
        if(weapon.InReload || weapon.Clip1<=0 || yieldForManualReload)
        {
            Release(weapon,state);
            return state;
        }
        yielded.Remove(handle);
        if(state.AppliedTick is null || observed-now<RefreshTicks)
        {
            int locked=checked(now+HoldTicks);
            weapon.NextPrimaryAttackTick=locked;
            state.AppliedTick=locked;
            Utilities.SetStateChanged(weapon,"CBasePlayerWeapon","m_nNextPrimaryAttackTick");
        }
        return state;
    }

    // Called immediately after consuming the final paintball as well as when
    // the existing input pass observes empty/reloading or a manual request.
    // No reload timer or scan.
    public void Release(CCSWeaponBase weapon,State state)
    {
        int observed=weapon.NextPrimaryAttackTick;
        if(state.AppliedTick is int applied && observed==applied)
        {
            // Preserve the last paintball's cycle; do not keep the long gate.
            // During a native reload, restore only the pre-gate engine value.
            int ready=weapon.InReload ? state.NativeReadyTick :
                Math.Max(state.NativeReadyTick,checked((int)Math.Ceiling(state.NextShotTick)));
            weapon.NextPrimaryAttackTick=ready;
            state.NativeReadyTick=ready;
            Utilities.SetStateChanged(weapon,"CBasePlayerWeapon","m_nNextPrimaryAttackTick");
        }
        else state.NativeReadyTick=observed;
        state.AppliedTick=null;
        if(weapon.InReload || state.ManualYield || (weapon.Clip1<=0 && HasReserve(weapon)))
            yielded.Add(weapon.EntityHandle.Raw);
        else yielded.Remove(weapon.EntityHandle.Raw);
    }
    private static bool HasReserve(CCSWeaponBase weapon)=>weapon.ReserveAmmo.Length>0 && weapon.ReserveAmmo[0]>0;
    // Called after the engine's entity think, only for previously yielded gates.
    // This closes the window between native reload completion and the regular input pass.
    // An event escaping in the same engine call still cannot be undone by this callback.
    public void RearmAfterThink(string marker,int now)
    {
        if(yielded.Count==0)return;
        rearmScratch.Clear();
        foreach(uint handle in yielded)rearmScratch.Add(handle);
        foreach(uint handle in rearmScratch)
        {
            var weapon=new CHandle<CCSWeaponBase>(handle).Value;
            if(weapon is not {IsValid:true} || weapon.EntityHandle.Raw!=handle || weapon.DesignerName!=marker || !states.TryGetValue(handle,out var state))
            { yielded.Remove(handle);continue; }
            if(weapon.InReload)continue;
            if(weapon.Clip1<=0)
            {
                if(!HasReserve(weapon))yielded.Remove(handle);
                continue;
            }
            // Do not cancel a still-eligible native manual reload request.
            if(state.ManualYield && HasReserve(weapon) && weapon.VData is {} data && data.Handle!=0 && weapon.Clip1<data.MaxClip1)continue;
            Hold(weapon,now);
        }
        rearmScratch.Clear();
    }
    public void RecheckAfterFire(CCSWeaponBase weapon,int now)
    {
        // Post-fire only: cannot prevent a fire event already emitted.
        if(weapon.Clip1>0 && !weapon.InReload)Hold(weapon,now);
        if(states.ContainsKey(weapon.EntityHandle.Raw))yielded.Add(weapon.EntityHandle.Raw);
    }
    public void Prune(string marker)
    {
        foreach(uint handle in states.Keys)
        {
            var weapon=new CHandle<CCSWeaponBase>(handle).Value;
            if(weapon is not {IsValid:true} || weapon.EntityHandle.Raw!=handle || weapon.DesignerName!=marker)
            { states.Remove(handle);yielded.Remove(handle); }
        }
    }
    public void Restore(string marker)
    {
        try
        {
            foreach(var pair in states)
            {
                var weapon=new CHandle<CCSWeaponBase>(pair.Key).Value;
                if(weapon is not {IsValid:true} || weapon.DesignerName!=marker || pair.Value.AppliedTick is not int applied || weapon.NextPrimaryAttackTick!=applied)continue;
                weapon.NextPrimaryAttackTick=pair.Value.NativeReadyTick;
                Utilities.SetStateChanged(weapon,"CBasePlayerWeapon","m_nNextPrimaryAttackTick");
            }
        }
        finally { ForgetMap(); }
    }
    public void ForgetMap() { states.Clear();yielded.Clear();rearmScratch.Clear(); }
}

using System.Numerics;
using System.Runtime.InteropServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Utils;

namespace Paintball;

// Experimental engine-contact route; offsets from public Source2Mod gamedata
// (Linux 149 StartTouch, 150 Touch, 187 CollisionRulesChanged). No dependency
// on Source2Mod. A new game binary may change these indices. Test server only.
internal sealed class NativeBallContacts
{
    internal readonly record struct Contact(uint Other, string Designer, Vector3 Position, Vector3 Velocity, string Event);
    private sealed class Tracked
    {
        public required uint Handle, Owner;
        public Contact? First;
    }
    private readonly Dictionary<nint,Tracked> tracked = new();
    private VirtualFunctionVoid<CBaseEntity,CBaseEntity>? startTouch, touch;
    private static VirtualFunctionVoid<CBaseEntity>? collisionRules;
    private Func<DynamicHook,HookResult>? startCallback, touchCallback;
    private bool startHooked, touchHooked;
    private int gameThreadId;
    internal bool Prepared => startHooked && touchHooked;
    internal Exception? Fault { get; private set; }
    internal void Prepare(CDynamicProp sample)
    {
        if(Prepared)return;
        if(!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture!=Architecture.X64)
            throw new PlatformNotSupportedException("Paintball contact probe requires Linux x64");
        if(!sample.IsValid || sample.DesignerName is not ("prop_dynamic" or "prop_dynamic_override" or "dynamic_prop"))
            throw new InvalidOperationException("Paintball unexpected contact probe class");
        try
        {
            gameThreadId=Environment.CurrentManagedThreadId;
            startTouch=new VirtualFunctionVoid<CBaseEntity,CBaseEntity>(sample,149);
            touch=new VirtualFunctionVoid<CBaseEntity,CBaseEntity>(sample,150);
            collisionRules=new VirtualFunctionVoid<CBaseEntity>(sample,187);
            if(startTouch.Handle==IntPtr.Zero || touch.Handle==IntPtr.Zero || collisionRules.Handle==IntPtr.Zero)
                throw new InvalidOperationException("Paintball contact functions unavailable");
            startCallback=hook=>Record(hook,"StartTouch");
            touchCallback=hook=>Record(hook,"Touch");
            startTouch.Hook(startCallback,HookMode.Pre);startHooked=true;
            touch.Hook(touchCallback,HookMode.Pre);touchHooked=true;
        }
        catch { Release(); throw; }
    }
    internal void Track(CDynamicProp prop,uint owner)
    {
        if(!Prepared || !prop.IsValid)throw new InvalidOperationException("Paintball contact route not initialized");
        tracked.Add(prop.Handle,new Tracked { Handle=prop.EntityHandle.Raw,Owner=owner });
    }
    internal bool TryGet(nint pointer,uint handle,out Contact contact)
    {
        contact=default;
        if(!tracked.TryGetValue(pointer,out var state) || state.Handle!=handle || state.First is not {} hit)return false;
        contact=hit;return true;
    }
    internal void Forget(CBaseEntity? prop)
    {
        if(tracked.Count!=0 && prop!=null)tracked.Remove(prop.Handle);
    }
    internal void Forget(nint pointer,uint handle)
    {
        if(tracked.TryGetValue(pointer,out var state) && state.Handle==handle)
            tracked.Remove(pointer);
    }
    internal void Clear() { tracked.Clear();Fault=null; }
    internal void Release()
    {
        Clear();
        try { if(touchHooked && touchCallback!=null)touch?.Unhook(touchCallback,HookMode.Pre); }
        finally
        {
            touchHooked=false;
            try { if(startHooked && startCallback!=null)startTouch?.Unhook(startCallback,HookMode.Pre); }
            finally { startHooked=false;touch=null;startTouch=null;touchCallback=null;startCallback=null;collisionRules=null; }
        }
    }
    private HookResult Record(DynamicHook hook,string kind)
    {
        // Never damage/remove/spawn or change the physics result from inside Touch.
        // Hooking an implementation may see unrelated entities; reject them by
        // pointer AND serial-bearing entity handle before reading collision data.
        try
        {
            if(Environment.CurrentManagedThreadId!=gameThreadId || tracked.Count==0)return HookResult.Continue;
            var prop=hook.GetParam<CBaseEntity>(0);
            if(prop==null || !tracked.TryGetValue(prop.Handle,out var state) || state.First!=null ||
               !prop.IsValid || prop.EntityHandle.Raw!=state.Handle)return HookResult.Continue;
            var other=hook.GetParam<CBaseEntity>(1);
            if(other==null || !other.IsValid)return HookResult.Continue;
            uint otherHandle=other.EntityHandle.Raw;
            if(otherHandle==state.Owner || otherHandle==state.Handle || tracked.ContainsKey(other.Handle))return HookResult.Continue;
            string name=other.DesignerName;
            if(name.StartsWith("trigger_",StringComparison.Ordinal) || name.StartsWith("point_",StringComparison.Ordinal))return HookResult.Continue;
            if(prop.AbsOrigin is not {} origin)return HookResult.Continue;
            var vel=prop.AbsVelocity;
            Vector3 p=new(origin.X,origin.Y,origin.Z),v=new(vel.X,vel.Y,vel.Z);
            if(!PaintVisualGeometry.Finite(p)||!PaintVisualGeometry.Finite(v))return HookResult.Continue;
            state.First=new Contact(otherHandle,name,p,v,kind);
        }
        catch(Exception e) { Fault=e; }
        return HookResult.Continue;
    }
    internal static void RefreshCollisionRules(CDynamicProp prop)
    {
        // Call only on a newly created paintball model. Published vtable slot,
        // not an API guarantee; schema readback is not proof of broadphase behavior.
        var fn=collisionRules;
        if(fn==null || fn.Handle==IntPtr.Zero)throw new InvalidOperationException("Paintball collision refresh unavailable");
        fn.Invoke(prop);
    }
}

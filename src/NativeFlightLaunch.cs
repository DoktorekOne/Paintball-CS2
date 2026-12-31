using System.Numerics;
using System.Runtime.InteropServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using V = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace Paintball;

// Experimental Linux x64 server route. No external plugin, no hooks, no fixed
// address/offset, no calls on players or weapons. If either signature fails to
// resolve, the existing Paintball visual failure path is used. A signature match
// alone is NOT proof of binary/ABI compatibility; use a test server only.
internal static class NativeFlightLaunch
{
    // Public CS2 signature catalogue: ModSharp SetMoveType and SetAbsVelocity (checked 2026-12-30).
    // See README for the exact upstream references and limitations.
    private const string MoveTypeLinux = "55 48 89 E5 41 57 49 89 FF 41 56 41 55 41 54 53 89 D3 48 81 EC ? ? ? ? 40 38 B7";
    private const string VelocityLinux = "55 48 89 E5 41 56 41 55 41 54 49 89 F4 53 48 89 FB 48 83 EC ? 80 BF ? ? ? ? ? 0F 84 ? ? ? ? F3 0F 10 87 ? ? ? ? 0F 2E 06 7A ? 75 ? F3 0F 10 87 ? ? ? ? 0F 2E 46 ? 7A ? 75 ? F3 0F 10 87 ? ? ? ? 0F 2E 46 ? 7A ? 0F 84";
    private static MemoryFunctionVoid<CBaseEntity,byte,byte>? setMoveType;
    private static MemoryFunctionVoid<CBaseEntity,V>? setVelocity;
    private static V? launchVector;

    internal static void Prepare()
    {
        if(setMoveType!=null && setVelocity!=null && launchVector!=null)return;
        if(!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture!=Architecture.X64)
            throw new PlatformNotSupportedException("Paintball experimental native flight supports Linux x64 game servers only");
        MemoryFunctionVoid<CBaseEntity,byte,byte>? movement=null;
        MemoryFunctionVoid<CBaseEntity,V>? velocity=null;
        string moveStatus="not resolved", velocityStatus="not resolved";
        try
        {
            movement=new MemoryFunctionVoid<CBaseEntity,byte,byte>(MoveTypeLinux);
            if(movement.Handle!=IntPtr.Zero) moveStatus="resolved";
        }
        catch(Exception e) { moveStatus=$"error ({e.GetType().Name})"; }
        try
        {
            velocity=new MemoryFunctionVoid<CBaseEntity,V>(VelocityLinux);
            if(velocity.Handle!=IntPtr.Zero) velocityStatus="resolved";
        }
        catch(Exception e) { velocityStatus=$"error ({e.GetType().Name})"; }
        if(movement==null || velocity==null || movement.Handle==IntPtr.Zero || velocity.Handle==IntPtr.Zero)
            throw new InvalidOperationException($"Paintball native flight signatures: SetMoveType={moveStatus}; SetAbsVelocity={velocityStatus}; no native movement call performed");
        launchVector=new V(0,0,0);
        setMoveType=movement;
        setVelocity=velocity;
    }

    internal static void Start(CDynamicProp model,MoveType_t mode,Vector3 velocity)
    {
        // Start is called only by BallModelVisual.Create on its own newly spawned CDynamicProp.
        // Source 2 supports the canonical class and its aliases; do not require the
        // exact allocation name to survive DispatchSpawn. Never accept arbitrary entities.
        if(!model.IsValid)
            throw new InvalidOperationException("Paintball launch rejected: model handle invalid before native call");
        string name=model.DesignerName;
        if(name is not ("prop_dynamic_override" or "prop_dynamic" or "dynamic_prop"))
            throw new InvalidOperationException($"Paintball launch rejected: designerName='{name}', expected dynamic prop or alias; no native call performed");
        if(mode!=MoveType_t.MOVETYPE_FLY && mode!=MoveType_t.MOVETYPE_FLYGRAVITY)
            throw new InvalidOperationException($"Paintball launch rejected: requested movement={mode} ({(byte)mode}); no native call performed");
        if(setMoveType==null || setVelocity==null || launchVector==null)
            throw new InvalidOperationException("Paintball native movement not prepared");
        // Native methods, invoked once per ball, on the main server thread.
        // MoveType_t and MoveCollide_t are byte enums. The vector is passed by pointer.
        setMoveType.Invoke(model,(byte)mode,(byte)MoveCollide_t.MOVECOLLIDE_DEFAULT);
        if(!model.IsValid || model.ActualMoveType!=mode)
            throw new InvalidOperationException($"Paintball native SetMoveType failed: designerName={name}, requested={mode}; actual={(model.IsValid ? model.ActualMoveType.ToString() : "invalid model")}");
        launchVector.X=velocity.X; launchVector.Y=velocity.Y; launchVector.Z=velocity.Z;
        setVelocity.Invoke(model,launchVector);
    }
    // Paintball: stop only a tracked projectile, after the contact hook has returned.
    internal static void StopForImpact(CDynamicProp model)
    {
        if(!model.IsValid || model.DesignerName is not ("prop_dynamic" or "prop_dynamic_override" or "dynamic_prop") ||
            setMoveType==null || setVelocity==null || launchVector==null)
            throw new InvalidOperationException("Paintball native projectile stop unavailable");
        launchVector.X=launchVector.Y=launchVector.Z=0f;
        setVelocity.Invoke(model,launchVector);
        setMoveType.Invoke(model,(byte)MoveType_t.MOVETYPE_NONE,(byte)MoveCollide_t.MOVECOLLIDE_DEFAULT);
        if(!model.IsValid || model.ActualMoveType!=MoveType_t.MOVETYPE_NONE || model.MoveType!=MoveType_t.MOVETYPE_NONE)
            throw new InvalidOperationException("Paintball native projectile stop rejected");
        var v=model.AbsVelocity;
        if(!float.IsFinite(v.X)||!float.IsFinite(v.Y)||!float.IsFinite(v.Z)||v.X*v.X+v.Y*v.Y+v.Z*v.Z>1f)
            throw new InvalidOperationException("Paintball projectile still moving");
    }

}

using System.Drawing;
using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using V = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace Paintball;

public sealed partial class PaintballPlugin
{
    // Event-driven only: no grenade-specific tick listener, timers, damage or physics hooks.
    // Shared paint budget and lifecycle are owned by the original splash renderer.
    private const int GrenadePaintMaxTracesPerTick = 24;
    private const int GrenadePaintMaxGroupsPerTick = 8;
    private int grenadePaintTick = int.MinValue, grenadePaintTraces, grenadePaintGroups;
    private bool grenadePaintWarning;
    private readonly V grenadeTraceStart = new(0,0,0), grenadeTraceEnd = new(0,0,0);
    private readonly TraceOptions grenadeTraceOptions = new()
    {
        InteractsAs = Contents.Hitbox,
        InteractsWith = Contents.Solid | Contents.WorldGeometry | Contents.StaticLevel | Contents.Window
    };
    // A downward ray, six shallow downward rays, and four slightly upward rays.
    // A native first hit stops each ray; we never trace through a wall to paint behind it.
    private static readonly Vector3[] GrenadePaintDirections =
    {
        -Vector3.UnitZ,
        new(1f,0f,-0.22f), new(-1f,0f,-0.22f),
        new(0.5f,0.8660254f,-0.22f), new(-0.5f,-0.8660254f,-0.22f),
        new(-0.5f,0.8660254f,-0.22f), new(0.5f,-0.8660254f,-0.22f),
        new(1f,0f,0.18f), new(-1f,0f,0.18f), new(0f,1f,0.18f), new(0f,-1f,0.18f)
    };

    private void ResetGrenadePaint()
    {
        grenadePaintTick=int.MinValue;
        grenadePaintTraces=grenadePaintGroups=0;
        grenadePaintWarning=false;
    }

    private HookResult OnPaintGrenadeDetonate(EventHegrenadeDetonate ev, GameEventInfo info)
    {
        if(!ready || !live || mapEnding || !cfg.GrenadePaintEnabled || !cfg.Splashes ||
           cfg.MaxSplashes==0 || splashWarningLogged || grenadePaintWarning ||
           pendingCleanup.Count!=0 || cleanupIdentityLost) return HookResult.Continue;
        try
        {
            // HE event coordinates are the actual engine detonation, not the player position.
            // Use the event synchronously; do not retain its native memory.
            Vector3 origin=new(ev.X,ev.Y,ev.Z);
            if(!PaintVisualGeometry.Finite(origin))return HookResult.Continue;
            var owner=ev.Userid;
            int paletteOffset=Random.Shared.Next(BallPalette.Length);
            Color color=BallPalette[paletteOffset];
            QueueGrenadeBurst(origin,color);
            var pawn=owner is {IsValid:true} ? owner.PlayerPawn.Value : null;
            CBaseEntity? ignore=pawn is {IsValid:true} ? pawn : null;
            int tick=Server.TickCount;
            if(grenadePaintTick!=tick)
            {
                grenadePaintTick=tick;
                grenadePaintTraces=grenadePaintGroups=0;
            }
            int epoch=generation;
            int created=0;
            int limit=Math.Min(cfg.GrenadePaintMaxSplashes,cfg.MaxSplashes);
            float now=Server.CurrentTime;
            // Start slightly above the native explosion point to avoid starting a hull in the floor.
            Vector3 start=origin+new Vector3(0,0,4f);
            SetVector(grenadeTraceStart,start);
            Span<Vector3> accepted=stackalloc Vector3[6];
            foreach(var ray in GrenadePaintDirections)
            {
                if(!live || epoch!=generation || mapEnding || splashWarningLogged ||
                   pendingCleanup.Count!=0 || cleanupIdentityLost || created>=limit ||
                   grenadePaintTraces>=GrenadePaintMaxTracesPerTick || grenadePaintGroups>=GrenadePaintMaxGroupsPerTick)break;
                SetVector(grenadeTraceEnd,start+Vector3.Normalize(ray)*cfg.GrenadePaintRadius);
                grenadePaintTraces++;
                var trace=Trace.TraceEndShape(grenadeTraceStart,grenadeTraceEnd,ignore,grenadeTraceOptions);
                if(!trace.DidHit() || trace.IsAllSolid || !float.IsFinite(trace.Fraction) ||
                   trace.Fraction<=0f || trace.Fraction>1f)continue;
                var target=trace.HitEntity();
                // Prefer stable map surfaces, never attach marks to players, grenades or moving objects.
                if(target is {IsValid:true} && target.DesignerName is not ("worldent" or "prop_static" or "func_brush"))continue;
                Vector3 point=trace.HasExactHitPoint ? To3(trace.HitPoint) : To3(trace.EndPos);
                Vector3 normal=To3(trace.Normal);
                if(!PaintVisualGeometry.Finite(point) || !PaintVisualGeometry.Finite(normal) ||
                   normal.LengthSquared()<0.01f || Vector3.DistanceSquared(origin,point)>MathF.Pow(cfg.GrenadePaintRadius+4f,2))continue;
                bool near=false;
                for(int i=0;i<created;i++)if(Vector3.DistanceSquared(accepted[i],point)<144f){near=true;break;}
                if(near)continue;
                // A line trace endpoint is the actual surface point: pass it as exact contact.
                // Use existing renderer, global cap, round cleanup and timed expiry.
                grenadePaintGroups++;
                TryAddSplash(point,point,normal,BallPalette[(paletteOffset+created)%BallPalette.Length],now);
                if(splashWarningLogged || !live || epoch!=generation || pendingCleanup.Count!=0 || cleanupIdentityLost)break;
                accepted[created++]=point;
            }
        }
        catch(Exception e)
        {
            grenadePaintWarning=true;
            Logger.LogWarning(e,"Paintball grenade visuals disabled until next map; native HE and marker gameplay unchanged");
        }
        return HookResult.Continue;
    }
}

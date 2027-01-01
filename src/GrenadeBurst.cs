using System.Drawing;
using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace Paintball;

public sealed partial class PaintballPlugin
{
    // R6: one engine particle-system entity, no flying props or extra decals.
    private const string GrenadeBurstResource="particles/paintball/grenade_paint_burst.vpcf";
    private const int BurstPendingLimit=2, BurstActiveLimit=4;
    private const float BurstLifetime=1.2f;
    private readonly record struct BurstRequest(Vector3 Origin,Color Color,int Epoch);
    private readonly record struct BurstActive(uint Handle,float Expires);
    private readonly Queue<BurstRequest> burstPending=new(BurstPendingLimit);
    private readonly Queue<BurstActive> burstActive=new(BurstActiveLimit);
    private bool burstManifestSubmitted,burstFailed,burstLogged;

    private void QueueGrenadeBurst(Vector3 origin,Color color)
    {
        if(!cfg.GrenadeBurstEnabled || !burstManifestSubmitted || burstFailed ||
           !live || mapEnding || burstPending.Count>=BurstPendingLimit)return;
        burstPending.Enqueue(new BurstRequest(origin,color,generation));
    }

    private void UpdateGrenadeBurst()
    {
        if(burstPending.Count==0 && burstActive.Count==0)return;
        float now=Server.CurrentTime;
        while(burstActive.TryPeek(out var old) && now>=old.Expires)
            RemoveRetiredBall(burstActive.Dequeue().Handle);
        if(!live || mapEnding || burstFailed || pendingCleanup.Count!=0 || cleanupIdentityLost)
        { burstPending.Clear(); return; }
        if(!burstPending.TryDequeue(out var request) || request.Epoch!=generation || burstActive.Count>=BurstActiveLimit)return;
        CParticleSystem? particle=null;
        try
        {
            particle=Utilities.CreateEntityByName<CParticleSystem>("info_particle_system");
            if(particle is not {IsValid:true})throw new InvalidOperationException("Particle entity unavailable");
            particle.EffectName=GrenadeBurstResource;
            particle.StartActive=true;
            particle.TintCP=1;
            particle.Tint=Color.FromArgb(255,request.Color.R,request.Color.G,request.Color.B);
            particle.Teleport(ToV(request.Origin+new Vector3(0,0,8f)),new QAngle(0,0,0),null);
            particle.DispatchSpawn();
            if(!particle.IsValid)throw new InvalidOperationException("Particle entity invalid after spawn");
            if(!live || mapEnding || request.Epoch!=generation)return;
            burstActive.Enqueue(new BurstActive(particle.EntityHandle.Raw,now+BurstLifetime));
            QueueGrenadeCascade(particle.EntityHandle.Raw,request.Origin+new Vector3(0,0,8f),request.Epoch);
            particle=null;
            if(!burstLogged)
            {
                burstLogged=true;
                Logger.LogInformation("Paintball grenade FX: particle entity spawned; asset visibility/tint require client confirmation");
            }
        }
        catch(Exception e)
        {
            burstFailed=true;
            ClearGrenadeBurst();
            Logger.LogWarning(e,"Paintball grenade FX disabled until next map; native HE and surface paint retained");
        }
        finally { if(particle!=null)RemoveSafely(particle); }
    }

    private void ClearGrenadeBurst()
    {
        grenadeCascades.Clear();
        burstPending.Clear();
        while(burstActive.TryDequeue(out var old))RemoveRetiredBall(old.Handle);
    }
    private void ForgetGrenadeBurstMap()
    {
        grenadeCascades.Clear(); cascadeFailed=cascadeLogged=false;
        burstPending.Clear(); burstActive.Clear(); burstFailed=burstLogged=false;
    }
}

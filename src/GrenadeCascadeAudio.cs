using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace Paintball;

public sealed partial class PaintballPlugin
{
    // Variant C: 25 existing impacts; dense onset, then an irregular fading tail.
    // The existing networked grenade particle is the spatial emitter. No new
    // entities, assets, timers, damage, or changes to the particle itself.
    private static readonly int[] CascadeMs =
    {
        0, 0, 8, 12, 18, 24, 30, 38, 46, 55,
        64, 74, 85, 97, 110, 125, 141, 158, 177, 198,
        221, 246, 274, 305, 340
    };
    private const int CascadeMaxPerTick=12, CascadeMaxPerSourcePerTick=4;
    private const int CascadeSettleTicks=2;
    private const float CascadeMaxAge=0.65f;
    private sealed class GrenadeCascade
    {
        public required uint Handle;
        public required Vector3 Origin;
        public required int Epoch, SpawnTick;
        public float Start=-1f;
        public int Next, Previous=-1;
    }
    private readonly List<GrenadeCascade> grenadeCascades=new(BurstActiveLimit);
    private string[]? cascadeEvents;
    private bool cascadeFailed,cascadeLogged;

    private void QueueGrenadeCascade(uint handle,Vector3 origin,int epoch)
    {
        if(!cfg.ImpactSoundEnabled || cfg.ImpactSoundVolume<=0f || cascadeFailed ||
           !live || mapEnding || epoch!=generation || grenadeCascades.Count>=BurstActiveLimit)return;
        try
        {
            cascadeEvents??=new[]{cfg.AudioPrefix+".Impact1",cfg.AudioPrefix+".Impact2",cfg.AudioPrefix+".Impact3",cfg.AudioPrefix+".Impact4"};
            grenadeCascades.Add(new GrenadeCascade{Handle=handle,Origin=origin,Epoch=epoch,SpawnTick=Server.TickCount});
        }
        catch(Exception e) { DisableGrenadeCascade(e); }
    }

    private void DisableGrenadeCascade(Exception e)
    {
        cascadeFailed=true;
        grenadeCascades.Clear();
        Logger.LogWarning(e,"Paintball grenade cascade audio disabled until next map; visual and native HE unchanged");
    }

    private void UpdateGrenadeCascade()
    {
        if(grenadeCascades.Count==0)return;
        if(!ready || !live || mapEnding || cascadeFailed)
        { grenadeCascades.Clear(); return; }
        try
        {
            int tick=Server.TickCount, budget=CascadeMaxPerTick;
            float now=Server.CurrentTime;
            // Oldest first. A per-source limit prevents a single explosion from
            // consuming the whole tick; late work is dropped rather than replayed.
            for(int i=0;i<grenadeCascades.Count;)
            {
                var c=grenadeCascades[i];
                if(c.Epoch!=generation || (c.Start>=0f && now-c.Start>CascadeMaxAge))
                { grenadeCascades.RemoveAt(i); continue; }
                if(unchecked(tick-c.SpawnTick)<CascadeSettleTicks){i++;continue;}
                var source=new CHandle<CParticleSystem>(c.Handle).Value;
                if(source is not {IsValid:true} || source.EntityHandle.Raw!=c.Handle ||
                   source.AbsOrigin is not {} actual || !float.IsFinite(actual.X)||!float.IsFinite(actual.Y)||!float.IsFinite(actual.Z)||
                   Vector3.DistanceSquared(new Vector3(actual.X,actual.Y,actual.Z),c.Origin)>4f)
                { grenadeCascades.RemoveAt(i); continue; }
                if(c.Start<0f)c.Start=now;
                float elapsed=(now-c.Start)*1000f;
                int sent=0;
                while(c.Next<CascadeMs.Length && CascadeMs[c.Next]<=elapsed+0.5f &&
                      budget>0 && sent<CascadeMaxPerSourcePerTick)
                {
                    int n=c.Next++;
                    if(elapsed-CascadeMs[n]>120f)continue;
                    // No consecutive duplicate event; random gain follows a
                    // decreasing envelope. Keep pitch at the existing API default.
                    int pick=Random.Shared.Next(3);
                    if(c.Previous<0)pick=Random.Shared.Next(4);
                    else if(pick>=c.Previous)pick++;
                    c.Previous=pick;
                    float progress=CascadeMs[n]/340f;
                    float gain=(0.95f-0.76f*progress)*(0.80f+0.20f*Random.Shared.NextSingle());
                    budget--; sent++;
                    uint guid=source.EmitSound(cascadeEvents![pick],volume:cfg.ImpactSoundVolume*gain);
                    // A synchronous lifecycle transition may clear the list/source.
                    if(!ready || !live || mapEnding || c.Epoch!=generation)return;
                    if(!cascadeLogged)
                    {
                        cascadeLogged=true;
                        Logger.LogInformation("Paintball grenade cascade: first impact submitted; guid={Guid}; 25 scheduled impacts; client mixing and audibility require live confirmation",guid);
                    }
                }
                if(c.Next>=CascadeMs.Length)grenadeCascades.RemoveAt(i);else i++;
            }
        }
        catch(Exception e) { DisableGrenadeCascade(e); }
    }
}

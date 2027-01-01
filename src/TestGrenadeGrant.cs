using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;

namespace Paintball;

public sealed partial class PaintballPlugin
{
    // Development-only grant. Never refills after a throw or a respawn in the same round.
    // Full controller handles include their serial; no stale player wrappers are stored.
    private readonly HashSet<uint> testGrenadeRecipients = new();
    private bool testGrenadeWarning;

    private void ResetTestGrenadeGrants()
    {
        testGrenadeRecipients.Clear();
        testGrenadeWarning=false;
    }

    private void QueueRoundTestGrenades()
    {
        if(!cfg.GrenadeTestAutoGive || !ready || !live || mapEnding)return;
        int epoch=spawnEpoch, roundGeneration=generation;
        Server.NextFrame(()=>
        {
            if(!ready || !live || mapEnding || epoch!=spawnEpoch || roundGeneration!=generation)return;
            // Round-start fallback covers players whose spawn notification arrived before RoundStart.
            foreach(var player in Utilities.GetPlayers())TryGiveTestGrenade(player);
        });
    }

    private void TryGiveTestGrenade(CCSPlayerController player)
    {
        if(!cfg.GrenadeTestAutoGive || !ready || !live || mapEnding)return;
        try
        {
            if(!player.IsValid || !player.PawnIsAlive || player.TeamNum is not (2 or 3))return;
            uint controller=player.EntityHandle.Raw;
            if(testGrenadeRecipients.Contains(controller))return;
            var pawn=player.PlayerPawn.Value;
            if(pawn is not {IsValid:true} || pawn.WeaponServices is not {} services)return;
            // Existing HE satisfies the grant. No duplicate or inventory replacement.
            foreach(var handle in services.MyWeapons)
            {
                var item=handle.Value;
                if(item is {IsValid:true} && item.DesignerName=="weapon_hegrenade")
                {
                    testGrenadeRecipients.Add(controller);
                    return;
                }
            }
            // Record the attempt before invoking the engine, which may call back synchronously.
            // Respect native grenade limits. Do not retry every tick or force ammo changes.
            testGrenadeRecipients.Add(controller);
            var grenade=player.GiveNamedItem<CCSWeaponBase>("weapon_hegrenade");
            if(grenade is not {IsValid:true} && !testGrenadeWarning)
            {
                testGrenadeWarning=true;
                Logger.LogWarning("Paintball: test HE grant was refused by the engine; native inventory limits remain unchanged");
            }
        }
        catch(Exception e)
        {
            // Optional test aid must not stop marker gameplay if a grant fails.
            if(!testGrenadeWarning)
            {
                testGrenadeWarning=true;
                Logger.LogWarning(e,"Paintball: test HE grant failed; native gameplay unchanged");
            }
        }
    }
}

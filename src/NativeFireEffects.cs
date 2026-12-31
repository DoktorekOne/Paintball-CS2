using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.UserMessages;

namespace Paintball;

// Only the outbound temporary fire effect message, not EventWeaponFire or damage.
// This does not suppress client-predicted first-person effects.
internal static class NativeFireEffects
{
    public const int SoundMessageId = 208; // CMsgSosStartSoundEvent
    // Experimental exact-name candidates. Server event hash algorithm/case
    // must be confirmed by a matching runtime log; never mute all sounds.
    internal static bool IsMp7ShotSound(UserMessage message)
    {
        if(message.Id!=SoundMessageId || message.Type!="CMsgSosStartSoundEvent" ||
            !message.HasField("soundevent_hash"))return false;
        uint hash=message.ReadUInt("soundevent_hash");
        return hash==0x638875CFu || hash==0x872BC370u || hash==0xE2E5A1B2u || hash==0xEAE1E694u;
    }
    public const int MessageId = 452; // GE_FireBulletsId / CMsgTEFireBullets
    public static HookResult Filter(UserMessage message,uint expected,out bool schemaMatches)
    {
        // Fail open if schema changed or a message has no item definition.
        schemaMatches=message.Id==MessageId && message.Type=="CMsgTEFireBullets" &&
            message.HasField("item_def_index");
        if(!schemaMatches) return HookResult.Continue;
        return expected!=0u && message.ReadUInt("item_def_index")==expected
            ? HookResult.Stop : HookResult.Continue;
    }
}

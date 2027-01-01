using CounterStrikeSharp.API.Core;

namespace Paintball;

// Experimental, server-side, class-wide VData patch. No offsets, signatures,
// client commands, changes to damage/clip/reload or additional dependencies.
// VData is a resource shared by instances. Keep originals only within the map
// lifetime and restore in OnMapEnd/Unload/Stop before dropping the references.
internal sealed class NativeMarkerBullets
{
    private readonly Dictionary<nint, (CCSWeaponBaseVData Data, string Name, int Original)> changed = new();

    // Returns the original value only when a new patch was made.
    public int? Suppress(CCSWeaponBase weapon, string marker, bool required)
    {
        if(!weapon.IsValid || weapon.DesignerName!=marker)
            throw new InvalidOperationException("Unexpected marker entity");
        var data=weapon.VData;
        if(data==null || data.Handle==0)
        {
            if(required)throw new InvalidOperationException("Marker VData unavailable");
            return null; // Spawn callback may precede VData; checked again after GiveNamedItem/at round start.
        }
        if(!string.Equals(data.Name,marker,StringComparison.Ordinal))
            throw new InvalidOperationException($"Unexpected marker VData name: {data.Name}");
        int original=data.NumBullets;
        if(changed.ContainsKey(data.Handle))
        {
            if(original!=0)throw new InvalidOperationException("Marker VData changed externally");
            return null;
        }
        if(original==0)return null; // Already zero; not ours to restore.
        if(original<0 || original>32)throw new InvalidOperationException($"Unexpected marker NumBullets: {original}");
        changed.Add(data.Handle,(data,marker,original));
        data.NumBullets=0;
        if(data.NumBullets!=0)throw new InvalidOperationException("Marker NumBullets write not accepted");
        return original;
    }

    public bool IsSuppressed(CCSWeaponBase weapon,string marker)
    {
        var data=weapon.VData;
        return weapon.IsValid && weapon.DesignerName==marker && data!=null && data.Handle!=0 &&
            string.Equals(data.Name,marker,StringComparison.Ordinal) && data.NumBullets==0;
    }

    public void Restore()
    {
        try
        {
            foreach(var record in changed.Values)
                if(record.Data.Handle!=0 && string.Equals(record.Data.Name,record.Name,StringComparison.Ordinal) && record.Data.NumBullets==0)
                    record.Data.NumBullets=record.Original;
        }
        finally { changed.Clear(); }
    }
    public void ForgetMap()=>changed.Clear();
}

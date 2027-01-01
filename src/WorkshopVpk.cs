using System.Buffers.Binary;
using System.Text;

namespace Paintball;

// Read-only bounded validation for standalone Workshop VPKs. No resource extraction,
// no writes, and no network calls. Called only when install metadata changes.
internal static class WorkshopVpk
{
    internal static bool HasRequiredEntries(Stream stream,uint version,uint treeSize,Settings cfg)
    {
        if(version is not (1 or 2) || treeSize==0 || treeSize>262144)return false;
        int header=version==2?28:12;
        long dataStart=header+(long)treeSize;
        if(dataStart>stream.Length)return false;
        long dataSize=stream.Length-dataStart;
        if(version==2)
        {
            stream.Position=12;
            Span<byte> size=stackalloc byte[4];
            stream.ReadExactly(size);
            dataSize=BinaryPrimitives.ReadUInt32LittleEndian(size);
            if(dataSize>stream.Length-dataStart)return false;
        }
        var required=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(cfg.ShotSoundEnabled || cfg.ImpactSoundEnabled)
        {
            required.Add("soundevents/soundevents_addon.vsndevts_c");
            foreach(var name in new[]{"pb1","pb2","pb3","pb4","pbg"})
                required.Add($"{cfg.AudioResourceDirectory}/{name}.vsnd_c");
        }
        if(cfg.GrenadeBurstEnabled && cfg.GrenadePaintEnabled)
        {
            required.Add("particles/paintball/grenade_paint_burst.vpcf_c");
            required.Add("particles/paintball/grenade_paint_spray.vpcf_c");
            required.Add("materials/paintball/grenade_paint_sheet.vtex_c");
            required.Add("materials/paintball/grenade_paint_streak.vtex_c");
            required.Add("particles/paintball/grenade_paint_spray_droplets.vpcf_c");
            required.Add("particles/paintball/grenade_paint_jets.vpcf_c");
            required.Add("particles/paintball/grenade_paint_jets_droplets.vpcf_c");
            required.Add("particles/paintball/grenade_liquid_yellow.vpcf_c");
            required.Add("particles/paintball/grenade_liquid_yellow_droplets.vpcf_c");
            required.Add("particles/paintball/grenade_liquid_green.vpcf_c");
            required.Add("particles/paintball/grenade_liquid_green_droplets.vpcf_c");
            required.Add("particles/paintball/grenade_liquid_pink.vpcf_c");
            required.Add("particles/paintball/grenade_liquid_pink_droplets.vpcf_c");
            required.Add("particles/paintball/grenade_liquid_violet.vpcf_c");
            required.Add("particles/paintball/grenade_liquid_violet_droplets.vpcf_c");
            required.Add("materials/paintball/liquid_red.vmat_c");
            required.Add("materials/paintball/liquid_blue.vmat_c");
            required.Add("materials/paintball/liquid_yellow.vmat_c");
            required.Add("materials/paintball/liquid_green.vmat_c");
            required.Add("materials/paintball/liquid_pink.vmat_c");
            required.Add("materials/paintball/liquid_violet.vmat_c");
        }
        var tree=new byte[(int)treeSize];
        stream.Position=header;
        stream.ReadExactly(tree);
        int pos=0;
        string? ReadName()
        {
            if(pos>=tree.Length)return null;
            int end=Array.IndexOf(tree,(byte)0,pos);
            if(end<0 || end-pos>4096)return null;
            string value=Encoding.UTF8.GetString(tree,pos,end-pos);
            pos=end+1;
            return value;
        }
        while(true)
        {
            string? ext=ReadName();
            if(ext==null)return false;
            if(ext.Length==0)return required.Count==0 && pos==tree.Length;
            while(true)
            {
                string? dir=ReadName();
                if(dir==null)return false;
                if(dir.Length==0)break;
                while(true)
                {
                    string? name=ReadName();
                    if(name==null)return false;
                    if(name.Length==0)break;
                    if(tree.Length-pos<18)return false;
                    var entry=tree.AsSpan(pos,18);
                    ushort preload=BinaryPrimitives.ReadUInt16LittleEndian(entry[4..]);
                    ushort archive=BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]);
                    uint offset=BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
                    uint length=BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
                    if(BinaryPrimitives.ReadUInt16LittleEndian(entry[16..])!=0xffff)return false;
                    pos+=18;
                    if(tree.Length-pos<preload)return false;
                    pos+=preload;
                    string path=(dir==" "?"":dir+"/")+name+(ext==" "?"":"."+ext);
                    if(!required.Contains(path))continue;
                    if((long)length+preload==0 || (length>0 && (archive!=0x7fff || (long)offset+length>dataSize)))return false;
                    required.Remove(path);
                }
            }
        }
    }
}

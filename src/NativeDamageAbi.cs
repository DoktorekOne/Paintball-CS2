using System.Globalization;
using System.Runtime.InteropServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;

namespace Paintball;

// Linux x64 only, experimental. Public Source2Mod SDK damage constructor and
// AlliedModders schema interfaces; see docs/ODBIOR-Paintball.md. No fixed damage
// member offsets, no manual health writes, no external plugin dependency.
internal sealed class NativeDamageAbi
{
    private const string CtorSignature = "49 BB 00 00 00 00 00 00 80 3F 55";
    private const string InfoClass = "CTakeDamageInfo", ResultClass = "CTakeDamageResult";
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint CreateInterface([MarshalAs(UnmanagedType.LPUTF8Str)] string name, nint status);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint FindScope(nint self, [MarshalAs(UnmanagedType.LPUTF8Str)] string module, nint binding);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint FindClass(nint self, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint ClassOps(int action, nint obj);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void DamageCtor(nint self, nint inflictor, nint attacker, nint ability,
        nint force, nint position, float damage, int damageType, int custom, nint additional);

    internal sealed record ClassLayout(int Size, int Alignment, ClassOps Ops);
    private sealed record Mapping(long Start, long End, string Permissions, string Path);
    internal ClassLayout Info { get; }
    internal ClassLayout Result { get; }
    internal DamageCtor Constructor { get; }
    private readonly Dictionary<string,int> resultOffsets;
    private NativeDamageAbi(ClassLayout info, ClassLayout result, DamageCtor constructor, Dictionary<string,int> offsets)
    { Info=info; Result=result; Constructor=constructor; resultOffsets=offsets; }

    internal static NativeDamageAbi Resolve()
    {
        if(!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture!=Architecture.X64)
            throw new PlatformNotSupportedException("Paintball native damage supports Linux x64 only");
        var maps=ReadMaps();
        string server=Path.GetFileName(Addresses.ServerPath);
        string schema=Path.GetFileName(Addresses.SchemaSystemPath);
        string module=maps.FirstOrDefault(x=>Path.GetFileName(x.Path)==schema)?.Path
            ?? throw new InvalidOperationException("Paintball schema module not loaded");
        if(!maps.Any(x=>Path.GetFileName(x.Path)==server && x.Permissions.Contains('x')))
            throw new InvalidOperationException("Paintball server module not loaded");
        nint lib=NativeLibrary.Load(module);
        try
        {
            var factory=Bind<CreateInterface>(NativeLibrary.GetExport(lib,"CreateInterface"),maps,schema);
            nint system=factory("SchemaSystem_001",0);
            // IAppSystem has 11 virtual entries; FindTypeScopeForModule is
            // the third ISchemaSystem method. ISchemaSystemTypeScope slot 2
            // returns a one-pointer SchemaMetaInfoHandle_t.
            var findScope=Bind<FindScope>(Slot(system,13,maps),maps,schema);
            nint scope=findScope(system,server,0);
            var findClass=Bind<FindClass>(Slot(scope,2,maps),maps,schema);
            var info=ReadClass(findClass(scope,InfoClass),InfoClass,280,maps,server);
            var result=ReadClass(findClass(scope,ResultClass),ResultClass,96,maps,server);
            var offsets=new Dictionary<string,int>();
            // Resolve every result member by the live schema before writing.
            var members=new (string Name,int Width)[]{("m_pOriginatingInfo",8),("m_nHealthLost",4),
                ("m_nHealthBefore",4),("m_flDamageDealt",4),("m_flPreModifiedDamage",4),
                ("m_nTotalledHealthLost",4),("m_flTotalledDamageDealt",4),("m_bWasDamageSuppressed",1)};
            var occupied=new HashSet<int>();
            foreach(var member in members)
            {
                int offset=Schema.GetSchemaOffset(ResultClass,member.Name);
                if(offset<0 || offset+member.Width>result.Size || offset%member.Width!=0 ||
                    (offset==0 && member.Name!="m_pOriginatingInfo"))
                    throw new InvalidOperationException("Paintball invalid result schema member "+member.Name);
                for(int i=offset;i<offset+member.Width;i++)
                    if(!occupied.Add(i)) throw new InvalidOperationException("Paintball overlapping result schema members");
                offsets.Add(member.Name,offset);
            }
            // Resolve the documented signature and ensure it is in executable
            // server memory. This cannot prove compatibility after a game update.
            nint address=NativeAPI.FindSignature(Addresses.ServerPath,CtorSignature);
            var ctor=Bind<DamageCtor>(address,maps,server);
            byte[] pattern=Convert.FromHexString(CtorSignature.Replace(" ",""));
            if(!InRange(maps,address,pattern.Length,'x',server)) throw new InvalidOperationException("Paintball constructor signature outside server");
            for(int i=0;i<pattern.Length;i++) if(Marshal.ReadByte(address,i)!=pattern[i])
                throw new InvalidOperationException("Paintball constructor bytes mismatch");
#pragma warning disable CS0618
            if(VirtualFunctions.CBaseEntity_TakeDamageOldFunc.Handle==0)
                throw new InvalidOperationException("Paintball CSS TakeDamageOld unavailable");
#pragma warning restore CS0618
            return new NativeDamageAbi(info,result,ctor,offsets);
        }
        finally { NativeLibrary.Free(lib); } // engine retains the already-loaded module
    }

    private static ClassLayout ReadClass(nint ptr,string name,int expected,List<Mapping> maps,string server)
    {
        // SchemaClassInfoData_t layout from AlliedModders s2sdk CS2 branch,
        // x64: name 8, size 32, alignment 40, class operations 104.
        if(!InRange(maps,ptr,112,'r')) throw new InvalidOperationException("Paintball class metadata inaccessible: "+name);
        nint text=Marshal.ReadIntPtr(ptr,8);
        if(!InRange(maps,text,name.Length+1,'r') || Marshal.PtrToStringUTF8(text,name.Length)!=name || Marshal.ReadByte(text,name.Length)!=0)
            throw new InvalidOperationException("Paintball class metadata identity mismatch: "+name);
        int size=Marshal.ReadInt32(ptr,32), alignment=Marshal.ReadByte(ptr,40);
        if(size!=expected || Schema.GetClassSize(name)!=size || alignment is not (1 or 2 or 4 or 8 or 16))
            throw new InvalidOperationException($"Paintball unsupported {name}: size={size}, align={alignment}, expected={expected}");
        var ops=Bind<ClassOps>(Marshal.ReadIntPtr(ptr,104),maps,server);
        return new ClassLayout(size,alignment,ops);
    }
    internal void InitResult(nint result,nint info,int damage)
    {
        Marshal.WriteIntPtr(result,resultOffsets["m_pOriginatingInfo"],info);
        Marshal.WriteInt32(result,resultOffsets["m_nHealthLost"],damage);
        Marshal.WriteInt32(result,resultOffsets["m_nHealthBefore"],0);
        Marshal.WriteInt32(result,resultOffsets["m_flDamageDealt"],BitConverter.SingleToInt32Bits(damage));
        Marshal.WriteInt32(result,resultOffsets["m_flPreModifiedDamage"],BitConverter.SingleToInt32Bits(damage));
        Marshal.WriteInt32(result,resultOffsets["m_nTotalledHealthLost"],damage);
        Marshal.WriteInt32(result,resultOffsets["m_flTotalledDamageDealt"],BitConverter.SingleToInt32Bits(damage));
        Marshal.WriteByte(result,resultOffsets["m_bWasDamageSuppressed"],0);
    }
    internal bool Suppressed(nint result)=>Marshal.ReadByte(result,resultOffsets["m_bWasDamageSuppressed"])!=0;
    internal static nint Allocate(ClassLayout layout)
    {
        nint p=Marshal.AllocHGlobal(layout.Size);
        if(p.ToInt64()%layout.Alignment!=0){Marshal.FreeHGlobal(p);throw new InvalidOperationException("Paintball object alignment mismatch");}
        return p;
    }
    internal static void Construct(ClassLayout layout,nint p)=>layout.Ops(4,p);
    internal static void Destroy(ClassLayout layout,nint p)=>layout.Ops(5,p);
    private static nint Slot(nint obj,int slot,List<Mapping> maps)
    {
        if(!InRange(maps,obj,8,'r'))throw new InvalidOperationException("Paintball invalid schema interface");
        nint table=Marshal.ReadIntPtr(obj);
        if(!InRange(maps,table,(slot+1)*8,'r'))throw new InvalidOperationException("Paintball invalid schema vtable");
        return Marshal.ReadIntPtr(table,slot*8);
    }
    private static T Bind<T>(nint ptr,List<Mapping> maps,string module) where T:Delegate
    {
        if(!InRange(maps,ptr,1,'x',module))throw new InvalidOperationException("Paintball missing native function in "+module);
        return Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }
    private static bool InRange(List<Mapping> maps,nint ptr,int size,char perm,string? module=null)
    {
        long n=ptr.ToInt64();
        return n>0 && size>0 && maps.Any(x=>n>=x.Start && n<=x.End-size && x.Permissions.Contains(perm) && (module==null||Path.GetFileName(x.Path)==module));
    }
    private static List<Mapping> ReadMaps()
    {
        var maps=new List<Mapping>();
        foreach(string line in File.ReadLines("/proc/self/maps"))
        {
            string[] p=line.Split(' ',6,StringSplitOptions.RemoveEmptyEntries);
            if(p.Length<5)continue;
            string[] r=p[0].Split('-');
            if(r.Length!=2)continue;
            if(long.TryParse(r[0],NumberStyles.HexNumber,CultureInfo.InvariantCulture,out long begin) &&
               long.TryParse(r[1],NumberStyles.HexNumber,CultureInfo.InvariantCulture,out long end))
                maps.Add(new Mapping(begin,end,p[1],p.Length==6?p[5].Trim():""));
        }
        return maps;
    }
}

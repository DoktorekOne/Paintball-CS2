using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text;
using System.Buffers.Binary;
using System.Security.Cryptography;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Modules.Commands;
using Microsoft.Extensions.Logging;

namespace Paintball;

// Only the documented Steamworks flat ABI, from the library already loaded by CS2.
// No Steam initialization, callback pump, vtable offsets, downloads via shell, or file writes.
internal sealed class WorkshopAudio : IDisposable
{
    private const uint Installed=4, NeedsUpdate=8, Downloading=16, Pending=32;
    private const uint Busy=NeedsUpdate|Downloading|Pending;
    private readonly Settings cfg;
    private readonly ILogger log;
    private readonly SteamUgc api=new();
    private bool disposed, active, requested, complete, warnedPlayers, refreshAttempted;
    private bool steamDeactivated, steamActivated, mapForwarded, waitedForSteam, missingFileLogged;
    private readonly bool hotReload;
    private long activatedAt;
    private string? forwarded;
    private InstallSnapshot? observedInstall, beforeRefresh, validatedSnapshot;
    private bool validatedAssets, assetWarning;
    private readonly record struct InstallSnapshot(string Path,ulong Size,uint Updated,long FileLength,long WriteTicks);
    private string? map, expected;
    private long started, requestAt, retryAt, nextPulse;
    private int stable, attempts;
    private uint? lastState;
    private static long Now=>Environment.TickCount64;
    internal WorkshopAudio(Settings cfg,ILogger log,bool hotReload) { this.cfg=cfg; this.log=log; this.hotReload=hotReload; }
    internal void SteamActivated() { if(disposed)return; steamDeactivated=false; steamActivated=true; activatedAt=Now; retryAt=0; nextPulse=0; }
    internal void SteamDeactivated() { steamDeactivated=true; steamActivated=false; api.Dispose(); requested=false; stable=0; observedInstall=null; validatedSnapshot=null; refreshAttempted=false; }
    internal void MapEnded() { active=false; map=null; }
    internal void MapStarted(string name)
    {
        if(disposed)return;
        active=false;
        if(!cfg.WorkshopAutoUpdate)
        {
            map=null; expected=null; forwarded=null;
            log.LogInformation("Paintball Workshop: manual VPK mode; plugin downloads and automatic refresh/remount disabled; addon {Id} must be available locally",cfg.WorkshopId);
            return;
        }
        if(expected!=null && string.Equals(expected,name,StringComparison.OrdinalIgnoreCase))
        {
            expected=null;
            log.LogInformation("Paintball Workshop: map {Map} returned after request for addon {Id}; actual mount/client audio still require confirmation",name,cfg.WorkshopId);
            return;
        }
        expected=null;
        mapForwarded=string.Equals(forwarded,name,StringComparison.OrdinalIgnoreCase);
        forwarded=null;
        // Do not turn a Workshop-map path or arbitrary arguments into a command.
        if(!Regex.IsMatch(name??"",@"\A[A-Za-z0-9_]{1,64}\z"))
        { log.LogWarning("Paintball Workshop: unsupported map identifier; automatic mount skipped"); return; }
        map=name;
        active=true; requested=false; complete=false; refreshAttempted=false; beforeRefresh=null; validatedSnapshot=null; assetWarning=false;
        warnedPlayers=false; waitedForSteam=false; missingFileLogged=false; started=Now; retryAt=0; stable=0; attempts=0; lastState=null; observedInstall=null;
        log.LogInformation("Paintball Workshop: map={Map}, id={Id}, checking install and automatic mount",map,cfg.WorkshopId);
        nextPulse=0;
        // Pulse is throttled to one second in the existing game-thread pre-world listener.
    }
    internal void Pulse()
    {
        if(disposed||!cfg.WorkshopAutoUpdate||!active||map==null||Now<nextPulse)return;
        nextPulse=Now+1_000;
        try { Advance(); }
        catch(Exception e) { active=false; log.LogWarning(e,"Paintball Workshop: automatic operation stopped; gameplay and cached files unchanged"); }
    }
    // Only bare server-console map/changelevel commands; leave explicit options and other addons alone.
    // This lets the engine announce the addon at the original map transition even with players present.
    internal bool RedirectMapCommand(CommandInfo info)
    {
        if(disposed||info.ArgCount!=2)return false;
        string command=info.ArgByIndex(0).ToLowerInvariant();
        string target=info.ArgByIndex(1);
        if(command is not ("map" or "changelevel") || !Regex.IsMatch(target,@"\A[A-Za-z0-9_]{1,64}\z"))return false;
        try
        {
            if(!Server.IsMapValid(target))return false;
            string id=cfg.WorkshopId.ToString(CultureInfo.InvariantCulture);
            forwarded=target;
            Server.ExecuteCommand($"{command} {target} customgamemode={id} nomapvalidation=true");
            log.LogInformation("Paintball Workshop: forwarding console map command with addon {Id}",id);
            return true;
        }
        catch(Exception e) { forwarded=null; log.LogWarning(e,"Paintball Workshop: map forwarding failed; original command allowed"); return false; }
    }
    private void Advance()
    {
        if(!cfg.WorkshopAutoUpdate) { active=false; return; }
        long now=Now;
        if(!complete)
        {
            if(now-started>=120_000)
            {
                active=false;
                log.LogWarning("Paintball Workshop: update timeout for {Id}; no forced remount. Check Steam connection/library permissions and install location",cfg.WorkshopId);
                return;
            }
            if(steamDeactivated||now<retryAt)return;
            // Avoid invoking SteamUGC before the engine activates the server Steam API.
            // Hot reload can miss that callback: use BLoggedOn on the existing server interface.
            if((!steamActivated&&!hotReload) || !api.TryGetInterface(out nint ugc) ||
               !(api.IsLoggedOn() ?? (steamActivated && now-activatedAt>=5_000)))
            {
                retryAt=now+3_000;
                if(!waitedForSteam) { waitedForSteam=true;log.LogInformation("Paintball Workshop: waiting for game-server Steam login before update"); }
                return;
            }
            uint state=api.State(ugc,cfg.WorkshopId);
            if(lastState!=state) { lastState=state; log.LogInformation("Paintball Workshop: Steam item state={State} for {Id}",state,cfg.WorkshopId); }
            bool idleInstalled=(state&Installed)!=0 && (state&Busy)==0;
            InstallSnapshot? snapshot=idleInstalled?ReadInstalled(ugc):null;
            if(idleInstalled && snapshot==null && !missingFileLogged)
            {
                missingFileLogged=true;
                log.LogWarning("Paintball Workshop: Installed flag but install info or expected {Id}.vpk missing/unreadable/incompatible; checking Steam-managed library, not creating folders",cfg.WorkshopId);
            }
            if(requested && snapshot==null && (state&(Downloading|Pending))==0 && now-requestAt>=15_000 && attempts<3)
            { requested=false; stable=0; observedInstall=null; }
            if(!requested && (snapshot==null || !refreshAttempted))
            {
                // Check for an update even if Steam reports Installed. If already pending, wait without overlapping.
                refreshAttempted=true;
                if(snapshot is {} existing) beforeRefresh=existing;
                validatedSnapshot=null;
                bool pending=(state&(Downloading|Pending))!=0;
                if(!pending && attempts>=3) { retryAt=now+5_000; return; }
                if(!pending)attempts++;
                bool accepted=pending || api.Download(ugc,cfg.WorkshopId);
                if(!accepted)
                {
                    retryAt=now+5_000;
                    log.LogWarning("Paintball Workshop: Steam rejected DownloadItem({Id}); retrying missing assets, or retaining a compatible cache if available",cfg.WorkshopId);
                    return;
                }
                requested=true; requestAt=now; stable=0; observedInstall=null;
                log.LogInformation("Paintball Workshop: DownloadItem requested/already pending; id={Id}, prior state={State}; awaiting installed file",cfg.WorkshopId,state);
                return;
            }
            // An installed flag alone does not mean the VPK is physically present.
            // Require the same install record and valid header on three idle polls.
            if(snapshot is {} found && (!requested || now-requestAt>=5_000))
            {
                stable=observedInstall==found?stable+1:1;
                observedInstall=found;
            }
            else { stable=0; observedInstall=null; }
            if(stable<3 || observedInstall is not {} readyInstall)return;
            complete=true;
            log.LogInformation("Paintball Workshop: local VPK header and required asset entries verified; id={Id}, bytes={Bytes}, SteamUpdated={Updated}, requestedDownload={Requested}; latest published revision and client audio not proven",cfg.WorkshopId,readyInstall.FileLength,readyInstall.Updated,requested);
            ReportFingerprint(readyInstall);
            // A clean installed VPK plus an already forwarded map needs no second load.
            if(mapForwarded && (!requested || beforeRefresh==readyInstall)) { active=false; log.LogInformation("Paintball Workshop: cached addon already requested in map command; redundant reload skipped"); return; }
        }
        // Do not restart an occupied server just to refresh audio. Wait for an empty server.
        if(Utilities.GetPlayers().Any(p=>p.IsValid&&!p.IsBot&&!p.IsHLTV))
        {
            if(!warnedPlayers) { warnedPlayers=true; log.LogInformation("Paintball Workshop: remount deferred until server is empty or next map transition"); }
            return;
        }
        var target=map;
        if(string.IsNullOrEmpty(target) || !string.Equals(Server.MapName,target,StringComparison.OrdinalIgnoreCase)) { active=false; return; }
        if(!Server.IsMapValid(target)) { active=false; log.LogWarning("Paintball Workshop: map validity check failed, not reloading {Map}",target); return; }
        active=false; expected=target;
        string id=cfg.WorkshopId.ToString(CultureInfo.InvariantCulture);
        log.LogInformation("Paintball Workshop: requesting one engine map reload: {Map}, addon={Id}",target,id);
        Server.ExecuteCommand($"map {target} customgamemode={id} nomapvalidation=true");
    }
    private void ReportFingerprint(InstallSnapshot snapshot)
    {
        // Once per completed check and only for the small audio-only VPK.
        // No hashing of potentially large unrelated Workshop maps on game thread.
        if(snapshot.FileLength>2*1024*1024)return;
        try
        {
            using var stream=new FileStream(snapshot.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(stream.Length!=snapshot.FileLength)return;
            string hash=Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            log.LogInformation("Paintball Workshop: local VPK SHA256={Hash}",hash);
        }
        catch(IOException e) { log.LogWarning(e,"Paintball Workshop: VPK fingerprint unavailable"); }
        catch(UnauthorizedAccessException e) { log.LogWarning(e,"Paintball Workshop: VPK fingerprint unavailable"); }
    }
    private InstallSnapshot? ReadInstalled(nint ugc)
    {
        if(!api.TryGetInstall(ugc,cfg.WorkshopId,out string location,out ulong size,out uint updated))return null;
        try
        {
            string name=cfg.WorkshopId.ToString(CultureInfo.InvariantCulture)+".vpk";
            string path=Directory.Exists(location)?Path.Combine(location,name):location;
            if(!string.Equals(Path.GetFileName(path),name,StringComparison.OrdinalIgnoreCase)||!File.Exists(path))return null;
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(stream.Length<12)return null;
            Span<byte> header=stackalloc byte[12]; stream.ReadExactly(header);
            uint version=BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            uint tree=BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
            if(BinaryPrimitives.ReadUInt32LittleEndian(header)!=0x55AA1234 || version is not (1 or 2) ||
               tree==0 || (long)tree+(version==2?28:12)>stream.Length)return null;
            var found=new InstallSnapshot(path,size,updated,stream.Length,File.GetLastWriteTimeUtc(path).Ticks);
            if(validatedSnapshot!=found)
            {
                validatedAssets=WorkshopVpk.HasRequiredEntries(stream,version,tree,cfg);
                validatedSnapshot=found;
            }
            if(!validatedAssets)
            {
                if(!assetWarning)
                {
                    assetWarning=true;
                    log.LogWarning("Paintball Workshop: cached VPK missing required compiled resources or invalid directory; requesting update, id={Id}",cfg.WorkshopId);
                }
                return null;
            }
            return found;
        }
        catch(IOException) { return null; }
        catch(UnauthorizedAccessException) { return null; }
    }
    public void Dispose() { if(disposed)return; disposed=true; active=false; api.Dispose(); }

    private sealed class SteamUgc : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint Getter();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint GetState(nint self,ulong id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return:MarshalAs(UnmanagedType.I1)]
        private delegate bool DownloadItem(nint self,ulong id,[MarshalAs(UnmanagedType.I1)] bool highPriority);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return:MarshalAs(UnmanagedType.I1)]
        private delegate bool LoggedOn(nint self);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return:MarshalAs(UnmanagedType.I1)]
        private delegate bool GetInstallInfo(nint self,ulong id,out ulong size,[Out,MarshalAs(UnmanagedType.LPArray,SizeParamIndex=4)] byte[] folder,uint capacity,out uint updated);
        private nint library;
        private Getter? getter;
        private GetState? state;
        private DownloadItem? download;
        private Getter? gameServer;
        private LoggedOn? loggedOn;
        private GetInstallInfo? install;
        private readonly byte[] pathBuffer=new byte[4096];
        internal bool TryGetInterface(out nint ugc)
        {
            ugc=0;
            if(library==0&&!Bind())return false;
            ugc=getter!(); // Reacquire from the server context; never retain an interface across callbacks.
            return ugc!=0;
        }
        internal bool? IsLoggedOn()
        {
            if(gameServer==null||loggedOn==null)return null;
            nint server=gameServer();
            return server!=0 && loggedOn(server);
        }
        internal bool TryGetInstall(nint ugc,ulong id,out string path,out ulong size,out uint updated)
        {
            path=""; size=0; updated=0;
            if(install==null)return false;
            Array.Clear(pathBuffer);
            if(!install(ugc,id,out size,pathBuffer,(uint)pathBuffer.Length,out updated))return false;
            int end=Array.IndexOf(pathBuffer,(byte)0);
            if(end<=0)return false;
            path=Encoding.UTF8.GetString(pathBuffer,0,end);
            return size>0;
        }
        internal uint State(nint ugc,ulong id)=>state!(ugc,id);
        internal bool Download(nint ugc,ulong id)=>download!(ugc,id,false);
        private bool Bind()
        {
            string file=OperatingSystem.IsWindows()?"steam_api64.dll":"libsteam_api.so";
            using var process=Process.GetCurrentProcess();
            foreach(ProcessModule module in process.Modules)
            {
                if(!string.Equals(Path.GetFileName(module.FileName),file,StringComparison.OrdinalIgnoreCase))continue;
                if(!NativeLibrary.TryLoad(module.FileName,out nint lib))continue;
                bool keep=false;
                try
                {
                    nint get=0;
                    // Select a versioned accessor exported by the very same SDK library.
                    foreach(int ver in new[]{21,20})
                        if(NativeLibrary.TryGetExport(lib,$"SteamAPI_SteamGameServerUGC_v{ver:000}",out get))break;
                    if(get==0||!NativeLibrary.TryGetExport(lib,"SteamAPI_ISteamUGC_GetItemState",out nint st)||
                       !NativeLibrary.TryGetExport(lib,"SteamAPI_ISteamUGC_DownloadItem",out nint dl)||
                       !NativeLibrary.TryGetExport(lib,"SteamAPI_ISteamUGC_GetItemInstallInfo",out nint ins))continue;
                    getter=Marshal.GetDelegateForFunctionPointer<Getter>(get);
                    state=Marshal.GetDelegateForFunctionPointer<GetState>(st);
                    download=Marshal.GetDelegateForFunctionPointer<DownloadItem>(dl);
                    install=Marshal.GetDelegateForFunctionPointer<GetInstallInfo>(ins);
                    if(NativeLibrary.TryGetExport(lib,"SteamAPI_ISteamGameServer_BLoggedOn",out nint logged))
                    {
                        foreach(int ver in new[]{15,14,13})
                        {
                            if(!NativeLibrary.TryGetExport(lib,$"SteamAPI_SteamGameServer_v{ver:000}",out nint gs))continue;
                            gameServer=Marshal.GetDelegateForFunctionPointer<Getter>(gs);
                            loggedOn=Marshal.GetDelegateForFunctionPointer<LoggedOn>(logged);
                            break;
                        }
                    }
                    library=lib; keep=true; return true;
                }
                finally { if(!keep)NativeLibrary.Free(lib); }
            }
            return false;
        }
        public void Dispose()
        {
            getter=null; state=null; download=null; gameServer=null; loggedOn=null; install=null;
            if(library!=0) { NativeLibrary.Free(library); library=0; }
        }
    }
}

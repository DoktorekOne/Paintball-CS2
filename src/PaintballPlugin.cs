using System.Drawing;
using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.UserMessages;
using Microsoft.Extensions.Logging;
using V = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace Paintball;
public sealed partial class PaintballPlugin : BasePlugin
{
    public override string ModuleName => "Paintball";
    public override string ModuleVersion => "1.0.1";
    public override string ModuleAuthor => "Paintball contributors";
    private Settings cfg = new();
    private WorkshopAudio? workshop;
    private bool ready, live;
    private bool ballModelPrecached, modelWarningLogged, splashWarningLogged;
    private bool ballWarmupAttempted, splashWarmupAttempted;
    private int mapWarmupStage;
    private string warmupPhase = "round fallback";
    private float nativeGravityScale;
    // Rate-limited measurements of synchronous plugin work, not whole server tick time.
    private long nextSlowTickReport;
    private bool firstExpiryLogged;
    private readonly V traceStart = new(0,0,0), traceEnd = new(0,0,0);
    private int generation, spawnEpoch, cleanupTicks;
    // Full serial-bearing handles, retained only after failed removal.
    private readonly HashSet<uint> pendingCleanup = new();
    private const string fireEventWeapon = "mp7";
    private const uint markerItemDefinition = 33u;
    private readonly Dictionary<string,Action> purchaseRestores = new(StringComparer.Ordinal);
    private readonly HashSet<uint> disabledBuyZones = new();
    private bool canUseHooked, canAcquireHooked, equipmentHookWarning;
    private int equipmentMapGeneration;
    private readonly NativeHit nativeHit = new();
    private readonly NativeBallContacts nativeContacts = new();
    private bool nativeHitRouteLogged, nativeHitNoChangeLogged;
    private readonly HashSet<string> mapContactClasses = new(StringComparer.Ordinal);
    private readonly NativeMarkerBullets nativeMarkerBullets = new();
    private readonly MarkerAttackGate attackGate = new();
    private bool customShotLogged, escapedFireLogged, nativeReloadLogged, emptyGateLogged, manualGateLogged;
    private bool mapEnding, nativeImpactLogged;
    private bool markerSoundFailed, markerSoundLogged;
    private ImpactAudio? impactAudio;
    private string shotSoundEvent = "Paintball.Shot";
    private Action<CBaseEntity?>? cachedVisualCleanup;
    private Action<CDynamicProp,uint>? cachedTrackBall;
    private readonly LinkedList<Ball> balls = new();
    // Reuse detached list nodes, never live ball objects. The local hit snapshot
    // remains valid even when engine callbacks trigger a round transition.
    private Stack<LinkedListNode<Ball>> freeBallNodes = new();
    private V hullMin = new(0,0,0), hullMax = new(0,0,0);
    private readonly Queue<Splash> splashes = new(SplashEntityBudget/MarksPerSplash);
    private readonly TraceOptions traceOptions = new() { InteractsAs=Contents.Hitbox, InteractsWith=Contents.Solid|Contents.WorldGeometry|Contents.StaticLevel|Contents.Player|Contents.Hitbox|Contents.Window|Contents.PhysicsProp|Contents.CsgoMoveable|Contents.Debris };
    // Bright, opaque colors; selected exactly once per shot, never per tick.
    private static readonly Color[] BallPalette =
    {
        Color.FromArgb(255,65,65), Color.FromArgb(65,160,255),
        Color.FromArgb(60,230,90), Color.FromArgb(255,225,45),
        Color.FromArgb(255,145,35), Color.FromArgb(175,85,255),
        Color.FromArgb(255,85,190), Color.FromArgb(35,230,230)
    };
    private Color SelectBallColor(byte team) => cfg.BallColorMode == 2
        ? BallPalette[Random.Shared.Next(BallPalette.Length)]
        : (team == 2 ? cfg.TColor : cfg.CtColor);
    private sealed class Ball
    {
        public required uint PawnHandle, ControllerHandle, WeaponHandle;
        public required byte Team;
        public required Vector3 Velocity, LaunchPosition;
        public required Color Color;
        public float Age;
        public int ImpactSound=-1;
        public CBaseEntity? Visual;
        public nint ModelPointer;
        public uint ModelHandle;
    }
    // Every complete splash has exactly four marks. Store them inline rather than
    // allocating a List, backing array, copied array and record for each impact.
    private const int MarksPerSplash=4;
    private readonly record struct Splash(CPointWorldText Main,CPointWorldText A,CPointWorldText B,CPointWorldText C,float Expires);
    private int splashEntityCount;
    private const int SplashEntityBudget=192;

    public override void Load(bool hotReload)
    {
        try { cfg=Settings.Load(Path.Combine(ModuleDirectory,"paintball.cfg")); }
        catch(Exception e) { Logger.LogError(e,"Paintball CFG invalid or missing; mode not enabled"); return; }
        if(!cfg.Enabled) return;
        try { nativeHit.Prepare(); Logger.LogInformation("Paintball native damage preflight passed; live ABI still unverified"); }
        catch(Exception e) { Logger.LogError(e,"Paintball native damage unavailable; paintball not enabled"); return; }
        cachedVisualCleanup=RemoveSafely;
        cachedTrackBall=nativeContacts.Track;
        if(cfg.ImpactSoundEnabled && cfg.ImpactSoundVolume>0f)
            impactAudio=new ImpactAudio(cfg,Logger,RemoveRetiredBall);
        shotSoundEvent=cfg.ShotSoundEvent;
        if(!cfg.WorkshopEnabled) Logger.LogInformation("Paintball custom audio disabled: no Workshop ID configured");
        freeBallNodes=new Stack<LinkedListNode<Ball>>(cfg.MaxBalls);
        hullMin=new V(-cfg.Radius,-cfg.Radius,-cfg.Radius);
        hullMax=new V(cfg.Radius,cfg.Radius,cfg.Radius);
        RegisterListener<Listeners.OnServerPrecacheResources>(manifest =>
        {
            ballModelPrecached=false;
            modelWarningLogged=false;
            try
            {
                manifest.AddResource(cfg.ModelPath);
                ballModelPrecached=true; // registered, not proof that the client loaded it
            }
            catch(Exception e) { Logger.LogWarning(e,"Paintball model registration failed; no flying visuals until next map"); }
            burstManifestSubmitted=false;
            if(cfg.GrenadeBurstEnabled && cfg.WorkshopEnabled)
            {
                try
                {
                    manifest.AddResource(GrenadeBurstResource);
                    burstManifestSubmitted=true;
                    Logger.LogInformation("Paintball grenade FX: resource submitted to manifest; loading not verified");
                }
                catch(Exception e) { Logger.LogWarning(e,"Paintball grenade FX manifest registration failed; surface paint retained"); }
            }
            // Audio registration is independent of model/gameplay readiness.
            // Workshop must already be mounted by the engine before manifest building.
            if((cfg.ShotSoundEnabled && cfg.ShotSoundVolume>0f) ||
               (cfg.ImpactSoundEnabled && cfg.ImpactSoundVolume>0f))
            {
                try
                {
                    manifest.AddResource("soundevents/soundevents_addon.vsndevts");
                    string audioDirectory=cfg.AudioResourceDirectory;
                    foreach(var sample in new[]{"pb1","pb2","pb3","pb4","pbg"})
                        manifest.AddResource($"{audioDirectory}/{sample}.vsnd");
                    Logger.LogInformation("Paintball: paintball audio resources submitted to map manifest; registration is not proof of loading or audibility");
                }
                catch(Exception e)
                {
                    Logger.LogWarning(e,"Paintball: paintball audio resource registration failed; gameplay unchanged");
                }
            }
        });
        RegisterListener<Listeners.OnPlayerTakeDamagePre>(OnDamage);
        RegisterListener<Listeners.OnEntityTakeDamagePre>(OnMapDamagePre);
        RegisterListener<Listeners.OnTick>(Tick);
        RegisterListener<Listeners.OnEntitySpawned>(OnEquipmentSpawned);
        RegisterEventHandler<EventBulletImpact>(OnNativeImpact);
        if(cfg.GrenadePaintEnabled) RegisterEventHandler<EventHegrenadeDetonate>(OnPaintGrenadeDetonate);
        if(cfg.GrenadePaintEnabled && cfg.GrenadeSuppressNativeEffects)
            RegisterEventHandler<EventHegrenadeDetonate>(OnNativeGrenadeDetonation, HookMode.Post);
        RegisterListener<Listeners.OnMapStart>(map=>
        {
            spawnEpoch++; live=false; mapEnding=false; nativeImpactLogged=false;
            // Never dereference a VData wrapper retained from a previous map.
            nativeMarkerBullets.ForgetMap();
            attackGate.ForgetMap(); customShotLogged=escapedFireLogged=nativeReloadLogged=emptyGateLogged=manualGateLogged=false;
            firstExpiryLogged=false;
            ResetGrenadePaint();
            grenadeDamageLogged=grenadeDamageWarning=grenadeRadiusFallbackLogged=false;
            ForgetGrenadeBurstMap();
            ResetNativeGrenadeEffects();
            ResetTestGrenadeGrants();
            markerSoundFailed=markerSoundLogged=false;
            impactAudio?.NewMap();
            nativeContacts.Clear();
            ballWarmupAttempted=splashWarmupAttempted=false; mapWarmupStage=1; nativeGravityScale=0; nextSlowTickReport=0;
            // Never resolve failed handles from the previous map in a new world.
            pendingCleanup.Clear(); cleanupTicks=0; cleanupIdentityLost=false;
            // Old world is gone; do not call Remove on wrappers from that world.
            generation++;
            while(balls.First is {} retired) { balls.RemoveFirst(); RecycleNode(retired); }
            splashes.Clear(); splashEntityCount=0;
            nativeHit.ForgetMap(); nativeHitRouteLogged=nativeHitNoChangeLogged=false;mapContactClasses.Clear();
            splashWarningLogged=false; cleanupWarningLogged=false;
            if(ready) ProtectPurchases();
            if(ready) workshop?.MapStarted(map);
        });
        // Run while the new world loads, including empty/hibernating servers.
        // Never create native entities from a worker thread. One stage per update.
        RegisterListener<Listeners.OnServerPreWorldUpdate>(OnPreWorldUpdate);
        RegisterListener<Listeners.OnMapEnd>(()=>
        {
            workshop?.MapEnded();
            nativeGrenadePending.Clear();
            disabledBuyZones.Clear(); equipmentMapGeneration++;
            spawnEpoch++; live=false; mapEnding=true; mapWarmupStage=0; RestoreAttackGate(); RestoreMarkerBullets(); Clear(); RetryCleanup(); ballModelPrecached=false; burstManifestSubmitted=false;
        });
        // The post-start event runs in addition to the existing round start check:
        // buy zones can be recreated by the native round reset.
        RegisterEventHandler<EventRoundPoststart>((_,_)=>
        {
            if(ready) ProtectPurchases();
            if(ready) DisableBuyZones();
            return HookResult.Continue;
        });
        RegisterEventHandler<EventRoundStart>((_,_)=>
        {
            live=false; Clear(); RetryCleanup();
            nativeGrenadePending.Clear();
            ResetTestGrenadeGrants();
            // Do not resume a dirty paintball round if removal keeps throwing.
            if(ready && (pendingCleanup.Count!=0 || cleanupIdentityLost))
                Stop(new InvalidOperationException("Previous round effects could not be removed"));
            if(ready) ProtectPurchases();
            if(ready) DisableBuyZones();
            if(ready) ProtectExistingMarkers();
            mapWarmupStage=0; warmupPhase="round fallback";
            if(ready && pendingCleanup.Count==0 && !cleanupIdentityLost) WarmSplashRenderer();
            if(ready && pendingCleanup.Count==0 && !cleanupIdentityLost) WarmBallModel();
            if(ready && (!nativeContacts.Prepared || !ballModelPrecached))
                Stop(new InvalidOperationException("Paintball native collision not prepared; no automatic legacy fallback"));
            live=ready && pendingCleanup.Count==0 && !cleanupIdentityLost;
            QueueRoundTestGrenades();
            return HookResult.Continue;
        });
        // RoundEnd may be dispatched synchronously inside the last lethal hit,
        // before HE detonation messages and paint/audio callbacks have finished.
        // Keep the entire mode live through the post-round interval. RoundStart
        // already clears the previous generation before enabling the next one.
        // MapEnd, Unload and Stop still perform their immediate teardown.
        RegisterEventHandler<EventPlayerSpawn>(OnSpawn);
        RegisterEventHandler<EventWeaponFire>(OnFire);
        RegisterEventHandler<EventWeaponReload>(OnReload);
        RegisterListener<Listeners.OnPlayerButtonsChanged>(OnMarkerButtonsChanged);
        RegisterListener<Listeners.OnServerPostEntityThink>(OnPostEntityThink);
        if(cfg.SuppressNativeFireEffects)
        {
            try { HookUserMessage(NativeFireEffects.MessageId, OnNativeFireEffect, HookMode.Pre); }
            catch(Exception e) { Logger.LogWarning(e,"Paintball: native fire effect hook unavailable; effects unchanged"); }
        }
        // Only the existing native MP7 suppression hook; impact audio is independent.
        if(cfg.SuppressNativeFireEffects || (cfg.GrenadePaintEnabled && cfg.GrenadeSuppressNativeEffects))
        {
            try
            {
                HookUserMessage(NativeFireEffects.SoundMessageId, OnNativeShotSound, HookMode.Pre);
            }
            catch(Exception e) { Logger.LogWarning(e,"Paintball: native MP7 sound filter unavailable"); }
        }
        foreach(var cmd in new[]{"buy","autobuy","rebuy","buymenu","buyammo1","buyammo2"})
            AddCommandListener(cmd,(player,_)=>ready && player!=null?HookResult.Handled:HookResult.Continue,HookMode.Pre);
        ready=true;
        try { PrepareEquipmentHooks(); }
        catch(Exception e) { Stop(e); return; }
        ProtectPurchases();
        if(ready && hotReload) DisableBuyZones();
        if(ready && hotReload) ProtectExistingMarkers();
        if(ready && cfg.WorkshopEnabled)
        {
            workshop=new WorkshopAudio(cfg,Logger,hotReload);
            RegisterListener<Listeners.OnGameServerSteamAPIActivated>(()=>workshop?.SteamActivated());
            RegisterListener<Listeners.OnGameServerSteamAPIDeactivated>(()=>workshop?.SteamDeactivated());
            foreach(var command in new[]{"map","changelevel"})
                AddCommandListener(command,(player,info)=>
                    ready && player==null && workshop!=null && workshop.RedirectMapCommand(info)
                    ?HookResult.Handled:HookResult.Continue,HookMode.Pre);
            if(hotReload) workshop.MapStarted(Server.MapName);
        }
        if(ready) Logger.LogInformation("Paintball {Version} enabled; engine contact route only; active from next round",ModuleVersion);
    }

    private void OnPreWorldUpdate(bool simulating)
    {
        if(ready && !mapEnding) workshop?.Pulse();
        if(mapWarmupStage==0 || !ready || mapEnding || live || pendingCleanup.Count!=0 || cleanupIdentityLost)return;
        warmupPhase="map pre-world";
        if(mapWarmupStage==1)
        {
            mapWarmupStage=2;
            ProtectPurchases();
            if(ready) DisableBuyZones();
            if(ready) WarmSplashRenderer();
        }
        else
        {
            // Precache may follow map start on some builds. RoundStart retains
            // the old fallback if registration never became available here.
            if(!ballModelPrecached)return;
            mapWarmupStage=0;
            WarmBallModel();
        }
    }

    // Keep Paintball zero-bullet protection as a second line of defense.
    // Paintball additionally locks primary fire on the weapon entity.
    private void ProtectExistingMarkers()
    {
        try
        {
            foreach(var weapon in Utilities.FindAllEntitiesByDesignerName<CCSWeaponBase>(cfg.Weapon))
                if(weapon.IsValid && weapon.DesignerName==cfg.Weapon)
                    ProtectMarker(weapon, true);
        }
        catch(Exception e) { Stop(e); }
    }
    private bool IsAllowedWeapon(string name) => name==cfg.Weapon ||
        name is "weapon_knife" or "weapon_knife_t" or "weapon_bayonet" or
            "weapon_c4" or "weapon_hegrenade" or "weapon_flashbang" or "weapon_smokegrenade" or "weapon_taser" ||
        name.StartsWith("weapon_knife_",StringComparison.Ordinal);

    private void OnEquipmentSpawned(CEntityInstance entity)
    {
        if(!ready || mapEnding || !entity.IsValid)return;
        string name=entity.DesignerName;
        if(name==cfg.Weapon)
        {
            try { ProtectMarker(entity.As<CCSWeaponBase>(), false); }
            catch(Exception e) { Stop(e); }
            return;
        }
        if(name!="func_buyzone" && (!name.StartsWith("weapon_",StringComparison.Ordinal) || IsAllowedWeapon(name)))return;
        // Native DispatchSpawn must finish before removal or trigger I/O. Re-resolve
        // the full serial-bearing handle; never retain a live wrapper across frames.
        uint handle=entity.EntityHandle.Raw; int mapGeneration=equipmentMapGeneration;
        Server.NextFrame(()=>
        {
            if(!ready || mapEnding || mapGeneration!=equipmentMapGeneration)return;
            var current=new CHandle<CBaseEntity>(handle).Value;
            if(current is not {IsValid:true} || current.DesignerName!=name)return;
            try
            {
                if(name=="func_buyzone") DisableBuyZone(current.As<CBuyZone>());
                else if(!IsAllowedWeapon(name)) current.AddEntityIOEvent("Kill",current,delay:0.1f);
            }
            catch(Exception e) { Stop(e); }
        });
    }
    private void ProtectMarker(CCSWeaponBase weapon, bool required)
    {
        var result=nativeMarkerBullets.Suppress(weapon,cfg.Weapon,required);
        if(required) attackGate.Hold(weapon,Server.TickCount);
        if(result is int original)
            Logger.LogInformation("Paintball: marker VData {Weapon} NumBullets {Before} -> 0; server field verified, bullet suppression not yet runtime verified",cfg.Weapon,original);
    }
    private void RestoreAttackGate()
    {
        try { attackGate.Restore(cfg.Weapon); }
        catch(Exception e) { Logger.LogError(e,"Paintball: failed restoring attack gate; restart server"); }
    }
    private void RestoreMarkerBullets()
    {
        try { nativeMarkerBullets.Restore(); }
        catch(Exception e) { Logger.LogError(e,"Paintball: failed restoring marker VData; restart server before using native marker gameplay"); }
    }
    private HookResult OnNativeImpact(EventBulletImpact ev, GameEventInfo info)
    {
        if(!ready || !live || nativeImpactLogged)return HookResult.Continue;
        var player=ev.Userid;
        var weapon=player?.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
        if(weapon is {IsValid:true} && weapon.DesignerName==cfg.Weapon)
        {
            nativeImpactLogged=true;
            Logger.LogWarning("Paintball: native bullet_impact observed while marker equipped; zero-bullet suppression not confirmed");
        }
        return HookResult.Continue;
    }

    private bool fireEffectHookFailed, fireEffectSchemaWarning, fireEffectMatchLogged;
    private HookResult OnNativeFireEffect(UserMessage message)
    {
        if(!ready || !live || !cfg.SuppressNativeFireEffects || fireEffectHookFailed)
            return HookResult.Continue;
        try
        {
            var result=NativeFireEffects.Filter(message,markerItemDefinition,out bool schemaMatches);
            if(!schemaMatches && !fireEffectSchemaWarning)
            {
                fireEffectSchemaWarning=true;
                Logger.LogWarning("Paintball: fire message schema/field mismatch; unmatched messages remain native");
            }
            if(result==HookResult.Stop && !fireEffectMatchLogged)
            {
                fireEffectMatchLogged=true;
                Logger.LogInformation("Paintball: first matching native fire message filtered for {Weapon}; local client effects not verified",cfg.Weapon);
            }
            return result;
        }
        catch(Exception e)
        {
            fireEffectHookFailed=true;
            Logger.LogWarning(e,"Paintball: native fire effect filter disabled; effects unchanged until reload");
            return HookResult.Continue;
        }
    }

    private bool shotSoundFailed, shotSoundLogged;
    private HookResult OnNativeShotSound(UserMessage message)
    {
        if(!ready||!live)return HookResult.Continue;
        if(FilterNativeGrenadeSound(message)==HookResult.Stop)return HookResult.Stop;
        if(!cfg.SuppressNativeFireEffects||shotSoundFailed)return HookResult.Continue;
        try
        {
            if(!NativeFireEffects.IsMp7ShotSound(message))return HookResult.Continue;
            if(!shotSoundLogged)
            {
                shotSoundLogged=true;
                Logger.LogInformation("Paintball: matching server MP7 sound event blocked; local prediction not affected");
            }
            return HookResult.Handled;
        }
        catch(Exception e)
        {
            shotSoundFailed=true;
            Logger.LogWarning(e,"Paintball: sound filter disabled until reload");
            return HookResult.Continue;
        }
    }
    // Native restrictions are independent of the client buy UI. The purchase
    // hook denies Buy/BuyWithCtrl only; native pickup and direct VIP grants of
    // allowed weapons keep their normal engine rules and limits.
    private void PrepareEquipmentHooks()
    {
        var use=VirtualFunctions.CCSPlayer_WeaponServices_CanUseFunc;
        var acquire=VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc;
        if(use.Handle==IntPtr.Zero || acquire.Handle==IntPtr.Zero)
            throw new InvalidOperationException("CSS equipment functions unavailable");
        use.Hook(OnCanUse,HookMode.Pre); canUseHooked=true;
        acquire.Hook(OnCanAcquire,HookMode.Pre); canAcquireHooked=true;
    }
    private HookResult OnCanUse(DynamicHook hook)
    {
        if(!ready)return HookResult.Continue;
        try
        {
            var weapon=hook.GetParam<CBasePlayerWeapon>(1);
            if(weapon is not {IsValid:true} || IsAllowedWeapon(weapon.DesignerName))return HookResult.Continue;
            hook.SetReturn(false);
            return HookResult.Stop;
        }
        catch(Exception e)
        {
            if(!equipmentHookWarning) { equipmentHookWarning=true; Logger.LogError(e,"Paintball equipment hook failed; native validation continues"); }
            return HookResult.Continue;
        }
    }
    private HookResult OnCanAcquire(DynamicHook hook)
    {
        if(!ready)return HookResult.Continue;
        var method=hook.GetParam<AcquireMethod>(2);
        if(method is not (AcquireMethod.Buy or AcquireMethod.BuyWithCtrl))return HookResult.Continue;
        hook.SetReturn(AcquireResult.NotAllowedForPurchase);
        return HookResult.Stop;
    }
    private void ReleaseEquipmentHooks()
    {
        try { if(canAcquireHooked) VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Unhook(OnCanAcquire,HookMode.Pre); }
        catch(Exception e) { Logger.LogError(e,"Could not unhook native purchase check; restart server"); }
        finally { canAcquireHooked=false; }
        try { if(canUseHooked) VirtualFunctions.CCSPlayer_WeaponServices_CanUseFunc.Unhook(OnCanUse,HookMode.Pre); }
        catch(Exception e) { Logger.LogError(e,"Could not unhook native weapon check; restart server"); }
        finally { canUseHooked=false; }
    }
    private void ProtectPurchases()
    {
        try
        {
            ForceCvarZero("mp_buytime");
            ForceCvarZero("mp_buy_anywhere");
            ForceCvarZero("mp_buy_during_immunity");
            ForceCvarZero("mp_buy_allow_guns");
            ForceCvarZero("mp_buy_allow_grenades");
            ForceCvarZero("mp_weapons_allow_typecount");
        }
        catch(Exception e) { Stop(e); }
    }
    private static ConVarType? NativeCvarType(string name)
    {
        ushort index=NativeAPI.GetConvarAccessIndexByName(name);
        return index==0?null:(ConVarType)NativeAPI.GetConvarType(index);
    }
    private void ForceCvarZero(string name)
    {
        switch(NativeCvarType(name))
        {
            case ConVarType.Float32: ForceCvarValue(name,0f,ConVarType.Float32); break;
            case ConVarType.Int32: ForceCvarValue(name,0,ConVarType.Int32); break;
            case ConVarType.UInt32: ForceCvarValue(name,0u,ConVarType.UInt32); break;
            case ConVarType.Bool: ForceCvarValue(name,false,ConVarType.Bool); break;
            default: throw new InvalidOperationException($"Missing or unsupported native purchase cvar {name}");
        }
    }
    private void ForceCvarValue<T>(string name,T desired,ConVarType expectedType) where T:struct
    {
        var cv=ConVar<T>.Find(name) ?? throw new InvalidOperationException($"Missing native purchase cvar {name}");
        var observed=cv.Value;
        if(EqualityComparer<T>.Default.Equals(observed,desired))return;
        // If a gamemode config overrides our zero, restore that new value when
        // the plugin is disabled. Never overwrite an external later change.
        purchaseRestores[name]=()=>
        {
            if(NativeCvarType(name)!=expectedType)return;
            var current=ConVar<T>.Find(name);
            if(current!=null && EqualityComparer<T>.Default.Equals(current.Value,desired))
                current.Value=observed;
        };
        cv.Value=desired;
        if(!EqualityComparer<T>.Default.Equals(cv.Value,desired))
            throw new InvalidOperationException($"Could not enforce {name}");
    }
    private void DisableBuyZone(CBuyZone zone)
    {
        if(!zone.IsValid || zone.Disabled)return;
        zone.AcceptInput("Disable");
        if(!zone.Disabled)throw new InvalidOperationException("Native buy zone remained enabled");
        disabledBuyZones.Add(zone.EntityHandle.Raw);
    }
    private void DisableBuyZones()
    {
        try
        {
            foreach(var zone in Utilities.FindAllEntitiesByDesignerName<CBuyZone>("func_buyzone"))
                DisableBuyZone(zone);
        }
        catch(Exception e) { Stop(e); }
    }
    private void RestorePurchases()
    {
        foreach(var restore in purchaseRestores.Values)
        {
            try { restore(); }
            catch(Exception e) { Logger.LogWarning(e,"Could not restore native purchase cvar"); }
        }
        purchaseRestores.Clear();
        foreach(uint handle in disabledBuyZones)
        {
            try
            {
                var zone=new CHandle<CBuyZone>(handle).Value;
                if(zone is {IsValid:true,Disabled:true} && zone.DesignerName=="func_buyzone")zone.AcceptInput("Enable");
            }
            catch(Exception e) { Logger.LogWarning(e,"Could not restore native buy zone"); }
        }
        disabledBuyZones.Clear();
    }
    public override void Unload(bool hotReload) { workshop?.Dispose(); workshop=null; ready=false; live=false; spawnEpoch++; Clear(); RetryCleanup(); ReleaseNativeContacts(); RestoreAttackGate(); RestoreMarkerBullets(); ReleaseEquipmentHooks(); RestorePurchases(); }
    private void ReleaseNativeContacts()
    {
        try { nativeContacts.Release(); }
        catch(Exception e) { Logger.LogError(e,"Paintball native contact unhook failed; restart server"); }
    }
    private void Stop(Exception e)
    {
        workshop?.Dispose(); workshop=null;
        ready=false; live=false; spawnEpoch++; Clear(); ReleaseNativeContacts(); RestoreAttackGate(); RestoreMarkerBullets(); ReleaseEquipmentHooks(); RestorePurchases();
        Logger.LogError(e,"Paintball stopped; native damage and purchases restored where possible. Paintball requires CS2 validation.");
    }
    private HookResult OnSpawn(EventPlayerSpawn ev,GameEventInfo info)
    {
        var p=ev.Userid;
        if(!ready||p is not {IsValid:true}||p.TeamNum<2)return HookResult.Continue;
        uint controller=p.EntityHandle.Raw, pawn=p.PlayerPawn.Raw;
        int epoch=spawnEpoch;
        Server.NextFrame(()=>
        {
            if(!ready||epoch!=spawnEpoch)return;
            var current=new CHandle<CCSPlayerController>(controller).Value;
            if(current is not {IsValid:true,PawnIsAlive:true}||current.TeamNum<2||current.PlayerPawn.Raw!=pawn)return;
            try
            {
                // Preserve the actual engine-issued knife (including skin), C4,
                // grenades and utility. Never recreate or duplicate the bomb.
                var services=current.PlayerPawn.Value?.WeaponServices;
                if(services==null)return;
                CCSWeaponBase? marker=null;
                foreach(var handle in services.MyWeapons)
                {
                    var item=handle.Value;
                    if(item is not {IsValid:true})continue;
                    var weapon=item.As<CCSWeaponBase>();
                    if(weapon.DesignerName==cfg.Weapon)
                    {
                        marker ??= weapon;
                        continue;
                    }
                    // Explicit allow-list, not a buy restriction list. Keep the
                    // engine-issued knife/skin, C4 and the four allowed utility items.
                    if(!IsAllowedWeapon(weapon.DesignerName))
                        weapon.AddEntityIOEvent("Kill",weapon,delay:0.1f);
                }
                // The native round system retains/reloads an existing marker.
                // Grant one only if the player spawned without it.
                marker ??= current.GiveNamedItem<CCSWeaponBase>(cfg.Weapon);
                if(marker is not {IsValid:true})throw new InvalidOperationException("Marker could not be issued");
                if(ready)ProtectMarker(marker,true);
                TryGiveTestGrenade(current);
            }
            catch(Exception e) { Stop(e); }
        });
        return HookResult.Continue;
    }
    private HookResult OnDamage(CCSPlayerPawn pawn,CTakeDamageInfo info)
    {
        if(nativeHit.IsOwnDamage(info)) return nativeHit.OnDamage(pawn,info);
        if(TryFilterPaintGrenadeDamage(pawn,info,out var grenadeResult))return grenadeResult;
        return FilterNativeMarkerDamage(info);
    }
    private HookResult OnMapDamagePre(CBaseEntity entity,CTakeDamageInfo info)
    {
        // Preserve the authorized synchronous projectile hit and the existing
        // player listener. Native MP7 bullets must not damage breakables either.
        if(!ready||!live||nativeHit.IsOwnMapDamage(info)||
           (info.BitsDamageType&DamageTypes_t.DMG_BULLET)==0||!NativeHit.IsMapDamageClass(entity.DesignerName))
            return HookResult.Continue;
        return FilterNativeMarkerDamage(info);
    }
    private HookResult FilterNativeMarkerDamage(CTakeDamageInfo info)
    {
        // Never block unrelated damage merely because our synchronous hit is in progress.
        if(!ready || !live)return HookResult.Continue;
        if((info.BitsDamageType & DamageTypes_t.DMG_BULLET)==0)return HookResult.Continue;
        var attacker=info.Attacker.Value;
        if(attacker is not {IsValid:true} || (!attacker.IsPlayerPawn() && attacker.DesignerName!="cs_player_controller"))
            return HookResult.Continue;
        // Use the weapon on this damage record; the currently equipped weapon
        // is not reliable for damage created by another plugin or delayed damage.
        var ability=info.Ability.Value;
        if(ability is {IsValid:true} && ability.DesignerName==cfg.Weapon)
            return BlockNativeBullet();
        var inflictor=info.Inflictor.Value;
        if(inflictor is {IsValid:true} && inflictor.DesignerName==cfg.Weapon)
            return BlockNativeBullet();
        // A valid, explicitly attributed foreign weapon is not our marker.
        if(ability is {IsValid:true} && ability.DesignerName.StartsWith("weapon_",StringComparison.Ordinal))
            return HookResult.Continue;
        // Engine bullets may identify the shooter instead of the weapon.
        // Fallback ONLY for player-sourced DMG_BULLET without another inflictor.
        // Plugins intentionally simulating such bullets are indistinguishable.
        var shooter=attacker.IsPlayerPawn() ? attacker.As<CCSPlayerPawn>()
            : attacker.As<CCSPlayerController>().PlayerPawn.Value;
        if(shooter is not {IsValid:true})return HookResult.Continue;
        if(inflictor is {IsValid:true} && inflictor.EntityHandle.Raw!=attacker.EntityHandle.Raw &&
            inflictor.EntityHandle.Raw!=shooter.EntityHandle.Raw)return HookResult.Continue;
        var active=shooter.WeaponServices?.ActiveWeapon.Value;
        if(active is {IsValid:true} && active.DesignerName==cfg.Weapon)
            return BlockNativeBullet();
        return HookResult.Continue;
    }
    private bool nativeBulletLogged;
    private HookResult BlockNativeBullet()
    {
        if(!nativeBulletLogged)
        {
            nativeBulletLogged=true;
            Logger.LogInformation("Paintball: first native marker bullet damage blocked; projectile damage is separate");
        }
        return HookResult.Handled;
    }
    // A native weapon_fire is a leak diagnostic, NEVER a paintball source.
    // Re-arm the gate when possible, but do not claim the already emitted event
    // was blocked. The independent bullet and damage filters stay active.
    private HookResult OnFire(EventWeaponFire ev,GameEventInfo info)
    {
        if(!ready || !live || mapEnding ||
           !(string.Equals(ev.Weapon,cfg.Weapon,StringComparison.Ordinal) ||
             string.Equals(ev.Weapon,fireEventWeapon,StringComparison.Ordinal)))return HookResult.Continue;
        try
        {
            var active=ev.Userid?.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
            if(active is {IsValid:true} && active.DesignerName==cfg.Weapon)
            {
                var weapon=active.As<CCSWeaponBase>();
                if(!nativeMarkerBullets.IsSuppressed(weapon,cfg.Weapon))ProtectMarker(weapon,true);
                attackGate.RecheckAfterFire(weapon,Server.TickCount);
            }
            if(!escapedFireLogged)
            {
                escapedFireLogged=true;
                Logger.LogWarning("Paintball: native weapon_fire observed; rearm requested; bullet/visual suppression requires live confirmation");
            }
        }
        catch(Exception e) { Stop(e); }
        return HookResult.Continue;
    }
    private void OnPostEntityThink()
    {
        if(!ready||!live||mapEnding)return;
        ProcessNativeGrenadeEffects();
        try { attackGate.RearmAfterThink(cfg.Weapon,Server.TickCount); }
        catch(Exception e) { Stop(e); }
    }
    // Observe the real engine reload event. Never synthesize a reload or ammo.
    private HookResult OnReload(EventWeaponReload ev,GameEventInfo info)
    {
        if(!ready || !live || nativeReloadLogged)return HookResult.Continue;
        var weapon=ev.Userid?.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
        if(weapon is not {IsValid:true} || weapon.DesignerName!=cfg.Weapon)return HookResult.Continue;
        nativeReloadLogged=true;
        Logger.LogInformation("Paintball: native weapon_reload observed; clip={Clip}; engine owns reload",weapon.Clip1);
        return HookResult.Continue;
    }
    // Eligibility only: do not consume, synthesize or forward the reload input.
    // Engine still decides whether/when it can start a reload.
    private static bool CanYieldForManualReload(CCSWeaponBase weapon,PlayerButtons buttons)
    {
        if((buttons&PlayerButtons.Reload)==0 || (buttons&PlayerButtons.Attack)!=0 ||
           weapon.InReload || weapon.Clip1<=0)return false;
        var data=weapon.VData;
        return data!=null && data.Handle!=0 && weapon.Clip1<data.MaxClip1 &&
            weapon.ReserveAmmo.Length>0 && weapon.ReserveAmmo[0]>0;
    }
    // Pre-think notification, not a blocking hook. In particular a short R tap
    // must not depend solely on the existing end-of-tick input scan.
    // Re-arm on attack press/reload release if the engine is not reloading.
    private void OnMarkerButtonsChanged(CCSPlayerController player,PlayerButtons pressed,PlayerButtons released)
    {
        if(!ready || !live || mapEnding ||
           ((pressed|released)&(PlayerButtons.Reload|PlayerButtons.Attack))==0)return;
        try
        {
            if(!player.IsValid || !player.PawnIsAlive || player.TeamNum<2)return;
            var active=player.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
            if(active is not {IsValid:true} || active.DesignerName!=cfg.Weapon)return;
            var weapon=active.As<CCSWeaponBase>();
            // Apply this notification's edges to the observed state, so that
            // an R release or simultaneous attack press cannot leave the gate open.
            var buttons=(player.Buttons|pressed)&~released;
            bool manual=CanYieldForManualReload(weapon,buttons);
            var state=attackGate.Hold(weapon,Server.TickCount,manual);
            if(manual && state.AppliedTick is null && !manualGateLogged)
            {
                manualGateLogged=true;
                Logger.LogInformation("Paintball: manual reload input observed; primary gate released; clip={Clip}; engine owns reload",weapon.Clip1);
            }
        }
        catch(Exception e) { Stop(e); }
    }
    private void ProcessMarkerInput()
    {
        if(mapEnding)return;
        int tick=Server.TickCount;
        if((tick&63)==0)attackGate.Prune(cfg.Weapon);
        bool? canPlay=null;
        foreach(var p in Utilities.GetPlayers())
        {
            if(!p.IsValid||!p.PawnIsAlive||p.TeamNum<2)continue;
            var pawn=p.PlayerPawn.Value;
            if(pawn is not {IsValid:true} || pawn.WeaponServices is not {} services)continue;
            var active=services.ActiveWeapon.Value;
            if(active is not {IsValid:true}||active.DesignerName!=cfg.Weapon)continue;
            var weapon=active.As<CCSWeaponBase>();
            var buttons=p.Buttons;
            // Keep the existing tick pass from re-locking a held, eligible R.
            // No additional loop: the native button notification handles edges.
            var gate=attackGate.Hold(weapon,tick,live && CanYieldForManualReload(weapon,buttons));
            if(!live || weapon.InReload || weapon.Clip1<=0 ||
               (buttons&PlayerButtons.Reload)!=0 || (buttons&PlayerButtons.Attack)==0 ||
               tick<gate.NativeReadyTick || tick<gate.NextShotTick ||
               services.As<CCSPlayer_WeaponServices>().NextAttack>Server.CurrentTime ||
               balls.Count>=cfg.MaxBalls || pendingCleanup.Count!=0 || cleanupIdentityLost)continue;
            if(canPlay is null)
            {
                var rules=Utilities.GetGameRules();
                canPlay=rules!=null && !rules.GamePaused && (!rules.FreezePeriod || rules.WarmupPeriod);
            }
            if(canPlay!=true)continue;
            if(!nativeMarkerBullets.IsSuppressed(weapon,cfg.Weapon))ProtectMarker(weapon,true);
            var data=weapon.VData ?? throw new InvalidOperationException("Marker VData unavailable");
            float cycle=data.CycleTime.Values[0];
            if(!float.IsFinite(cycle)||cycle<Server.TickInterval||cycle>5f)
                throw new InvalidOperationException("Invalid native marker cycle time");
            if(!QueueBall(p,pawn,weapon))continue;
            weapon.Clip1--;
            Utilities.SetStateChanged(weapon,"CBasePlayerWeapon","m_iClip1");
            // Preserve average native cycle at tick resolution, never catch up a backlog.
            gate.NextShotTick=Math.Max(tick-1.0,gate.NextShotTick)+cycle/Server.TickInterval;
            if(weapon.Clip1==0)
            {
                // Release on the last shot, not on the next scan. The engine
                // can now process its own auto-reload and reserve checks.
                attackGate.Release(weapon,gate);
                if(!emptyGateLogged)
                {
                    emptyGateLogged=true;
                    Logger.LogInformation("Paintball: empty magazine; primary gate released; native ready tick={Gate}, now={Now}",weapon.NextPrimaryAttackTick,tick);
                }
            }
            EmitMarkerSound(pawn);
            if(!customShotLogged)
            {
                customShotLogged=true;
                Logger.LogInformation("Paintball: first custom trigger shot; clip={Clip}, cycle={Cycle}, native gate tick={Gate}, now={Now}; client visual effects not verified",weapon.Clip1,cycle,weapon.NextPrimaryAttackTick,tick);
            }
        }
    }
    // Sound only: no synthetic weapon_fire, projectile, damage, particles or timers.
    // EmitSound uses the native sound system and the shooting pawn as its source.
    // A managed audio error must not disable accepted gameplay.
    private void EmitMarkerSound(CCSPlayerPawn pawn)
    {
        if(!cfg.ShotSoundEnabled || cfg.ShotSoundVolume<=0f || markerSoundFailed || !pawn.IsValid)return;
        try
        {
            uint guid=pawn.EmitSound(shotSoundEvent,volume:cfg.ShotSoundVolume,pitch:cfg.ShotSoundPitch);
            if(!markerSoundLogged)
            {
                markerSoundLogged=true;
                Logger.LogInformation("Paintball: marker sound submitted; event={Sound}; volume={Volume}; pitch={Pitch}; guid={Guid}; audibility requires live confirmation",shotSoundEvent,cfg.ShotSoundVolume,cfg.ShotSoundPitch,guid);
            }
        }
        catch(Exception e)
        {
            markerSoundFailed=true;
            Logger.LogWarning(e,"Paintball: marker sound disabled for this map after managed audio error; gameplay unchanged");
        }
    }
    private bool QueueBall(CCSPlayerController p,CCSPlayerPawn pawn,CCSWeaponBase weapon)
    {
        if(pawn.AbsOrigin is not {} origin)return false;
        var offset=pawn.ViewOffset;
        var angles=pawn.EyeAngles;
        var eye=new Vector3(origin.X+offset.X,origin.Y+offset.Y,origin.Z+offset.Z);
        var dir=ShotDirection.FromAngles(angles.X,angles.Y);
        if(!PaintVisualGeometry.Finite(eye)||!PaintVisualGeometry.Finite(dir))return false;
        var b=new Ball { ControllerHandle=p.EntityHandle.Raw,PawnHandle=p.PlayerPawn.Raw,WeaponHandle=weapon.EntityHandle.Raw,
            Team=pawn.TeamNum,Velocity=dir*cfg.Speed,LaunchPosition=eye,Color=SelectBallColor(pawn.TeamNum),ImpactSound=impactAudio?.Select()??-1 };
        if(!live)return false;
        int epoch=generation;
        if(!nativeContacts.Prepared || !ballModelPrecached)
            throw new InvalidOperationException("Paintball native contact route unavailable");
        // Launch once. Engine owns the flight and contacts.
        b.Visual=BallModelVisual.Create(eye,b.Velocity,nativeGravityScale,b.Color,cfg.VisualDiameter,
            cfg.ModelPath,cfg.ModelBaseDiameter,cachedVisualCleanup!,b.PawnHandle,cfg.Radius,
            cachedTrackBall);
        if(!live||epoch!=generation) { RemoveSafely(b.Visual);return false; }
        b.ModelPointer=b.Visual.Handle;
        b.ModelHandle=b.Visual.EntityHandle.Raw;
        if(freeBallNodes.TryPop(out var recycled))
        {
            recycled.Value=b;
            balls.AddLast(recycled);
        }
        else balls.AddLast(b);
        return true;
    }
    private void Tick()
    {
        // Retry failed removals even after Stop; no work on the normal empty path.
        if(pendingCleanup.Count!=0 && ++cleanupTicks>=64) { cleanupTicks=0; RetryCleanup(); }
        if(!ready)return;
        try
        {
            if(pendingCleanup.Count!=0 || cleanupIdentityLost)
                throw new InvalidOperationException("Paintball effect cleanup pending");
            long begin=System.Diagnostics.Stopwatch.GetTimestamp();
            if(nativeContacts.Fault is {} fault)throw new InvalidOperationException("Paintball native contact callback failed",fault);
            impactAudio?.Pulse();
            ProcessMarkerInput();
            UpdateGrenadeBurst();
            UpdateGrenadeCascade();
            Update();
            long end=System.Diagnostics.Stopwatch.GetTimestamp();
            double totalMs=System.Diagnostics.Stopwatch.GetElapsedTime(begin,end).TotalMilliseconds;
            if(totalMs>=8 && end>=nextSlowTickReport)
            {
                nextSlowTickReport=end+5*System.Diagnostics.Stopwatch.Frequency;
                Logger.LogWarning("Paintball: slow plugin tick; total_ms={Total:F2}; active={Balls}; splash_entities={Splashes}",
                    totalMs,balls.Count,splashEntityCount);
            }
            if(ready && (pendingCleanup.Count!=0 || cleanupIdentityLost))
                throw new InvalidOperationException("Paintball effect cleanup pending");
        }
        catch(Exception e) { Stop(e); }
    }
    private void Update()
    {
        bool timedSplashes=cfg.SplashCleanupMode==2 && splashes.Count!=0;
        if(!timedSplashes && (!live || balls.Count==0))return;
        float now=cfg.Splashes && cfg.SplashCleanupMode==2 ? Server.CurrentTime : 0f;
        while(timedSplashes && splashes.TryPeek(out var s)&&now>=s.Expires){RemoveSplash(splashes.Dequeue());}
        if(!live||balls.Count==0||pendingCleanup.Count!=0||cleanupIdentityLost)return;
        UpdateNativeContacts(now,Server.TickInterval);
    }
    private void UpdateNativeContacts(float now,float dt)
    {
        // Only lifetime/ownership and recorded engine events.
        int tick=Server.TickCount;
        int epoch=generation;
        for(var node=balls.First;node!=null && live && epoch==generation && pendingCleanup.Count==0 && !cleanupIdentityLost;)
        {
            var next=node.Next;
            var b=node.Value;
            b.Age+=dt;
            bool hasContact=nativeContacts.TryGet(b.ModelPointer,b.ModelHandle,out var hit);
            // No native entity reads for an ordinary flying ball. Stagger housekeeping
            // over eight ticks (~125 ms at 64 Hz); always verify identity on contact.
            if(!hasContact && b.Age<cfg.Lifetime && ((tick+(int)(b.ModelHandle&7))&7)!=0)
            { node=next;continue; }
            var owner=new CHandle<CCSPlayerController>(b.ControllerHandle).Value;
            var shooter=owner is {IsValid:true} && owner.PlayerPawn.Raw==b.PawnHandle ? owner.PlayerPawn.Value : null;
            if(shooter is not {IsValid:true} || shooter.TeamNum!=b.Team)
            { Drop(node);node=next;continue; }
            if(b.Visual is not {IsValid:true} model || model.EntityHandle.Raw!=b.ModelHandle)
            {
                if(!modelWarningLogged)
                { modelWarningLogged=true;Logger.LogWarning("Paintball native projectile disappeared before contact processing; no damage or paint synthesized"); }
                Drop(node);node=next;continue;
            }
            if(hasContact)
            {
                // Copy all event data before retiring the prop. Never remove an
                // entity or call damage from inside the physics callback itself.
                Drop(node,hit.Position);
                if(!live||epoch!=generation)break;
                if(hit.Designer=="player")
                {
                    var target=new CHandle<CCSPlayerPawn>(hit.Other).Value;
                    if(target is {IsValid:true} && target.EntityHandle.Raw==hit.Other && target.Health>0)
                    {
                        if(cfg.FriendlyFire||target.TeamNum!=b.Team)
                        {
                            uint ability=new CHandle<CBaseEntity>(b.WeaponHandle).Value is {IsValid:true}?b.WeaponHandle:uint.MaxValue;
                            byte attackerTeam=shooter.TeamNum,victimTeam=target.TeamNum;
                            bool applied=nativeHit.Apply(target,shooter,ability,cfg.Damage,hit.Position,cfg.FriendlyFire);
                            LogNativeDamage(applied,attackerTeam,victimTeam);
                        }
                    }
                }
                else
                {
                    bool goneOrBroken=false;
                    // An engine world contact can hide a more specific server entity.
                    // Reuse the existing post-contact hull probe, never query flight.
                    // Only world contacts can be refined, not player or named prop hits.
                    var originalHit=hit;
                    TraceResult? worldProbe=null;
                    if(hit.Designer=="worldent")
                    {
                        worldProbe=ProbeNativeContact(hit,b,shooter,dt);
                        if(worldProbe is {} probe && TryRefineWorldContact(hit,probe,b,dt,out var refined))
                            hit=refined;
                    }
                    // Log at most one contact per class (up to 12/map), not every hit.
                    // This distinguishes missed eligibility from actual engine damage.
                    bool logContact=hit.Designer!="worldent" && mapContactClasses.Count<12 && mapContactClasses.Add(hit.Designer);
                    if(NativeHit.IsMapDamageClass(hit.Designer))
                    {
                        var velocity=hit.Velocity.LengthSquared()>1f?hit.Velocity:b.Velocity;
                        // Prefer the original flight direction if physics stopped/reversed the
                        // instantaneous velocity on contact. Do not query or simulate flight.
                        if(!PaintVisualGeometry.Finite(velocity)||Vector3.Dot(velocity,b.Velocity)<=0f)velocity=b.Velocity;
                        if(logContact)
                        {
                            var prop=new CHandle<CBaseEntity>(hit.Other).Value;
                            if(prop is {IsValid:true} && prop.EntityHandle.Raw==hit.Other)
                                Logger.LogInformation("Paintball map contact: target={Target}; takes_damage={TakesDamage}; hp={Health}; event={Event}",hit.Designer,prop.TakesDamage,prop.Health,hit.Event);
                            else Logger.LogInformation("Paintball map contact: target={Target}; stale handle; no forced break",hit.Designer);
                        }
                        var result=nativeHit.ApplyMapObject(hit.Other,hit.Designer,shooter,b.WeaponHandle,cfg.Damage,hit.Position,velocity);
                        if(result is {} r)
                        {
                            goneOrBroken=r.GoneOrBroken;
                            if(logContact)Logger.LogInformation("Paintball native map damage: target={Target}; hp={Before}->{After}; suppressed={Suppressed}; force=nonzero; no forced break",
                                hit.Designer,r.Before,r.After?.ToString()??"removed",r.Suppressed);
                        }
                        else if(logContact)Logger.LogInformation("Paintball map damage skipped: target={Target}; eligibility or identity check; no forced break",hit.Designer);
                    }
                    else if(logContact)Logger.LogInformation("Paintball map contact: target={Target}; class not damage-enabled by plugin",hit.Designer);
                    // A map output may change the round. No paint on a destroyed
                    // object, no paint/iteration after a synchronous round reset.
                    if(!live||epoch!=generation)break;
                    if(!goneOrBroken && cfg.Splashes && cfg.MaxSplashes>0 && !splashWarningLogged)
                        PaintNativeContact(hit,b,shooter,now,dt,worldProbe,originalHit.Designer=="worldent");
                }
                node=next;continue;
            }
            if(b.Age>=cfg.Lifetime)
            {
                if(!firstExpiryLogged)
                {
                    firstExpiryLogged=true;
                    Logger.LogWarning("Paintball ball expired without a native contact; check world/player contact and tunneling; no synthetic hit");
                }
                Drop(node);
            }
            node=next;
        }
    }
    // Extended identity recovery is confined to physical props on a straight
    // (zero-gravity) flight. Other contacts retain the original local bound.
    private static bool IsPhysicalContactClass(string name) => name is
        "prop_physics" or "prop_physics_override" or "prop_physics_multiplayer";
    private Vector3 ContactProbeVelocity(NativeBallContacts.Contact hit,Ball b)
    {
        if(hit.Designer=="worldent" && nativeGravityScale==0f)return b.Velocity;
        return hit.Velocity.LengthSquared()>1f?hit.Velocity:b.Velocity;
    }
    private TraceResult? ProbeNativeContact(NativeBallContacts.Contact hit,Ball b,CCSPlayerPawn shooter,float dt)
    {
        // Exactly one native hull query AFTER an engine contact. No extra flight sampling.
        Vector3 velocity=ContactProbeVelocity(hit,b);
        if(!PaintVisualGeometry.Finite(velocity)||velocity.LengthSquared()<1f)return null;
        var direction=Vector3.Normalize(velocity);
        float length=MathF.Max(4f,cfg.Speed*dt+cfg.Radius*2f);
        float back=length;
        if(hit.Designer=="worldent" && nativeGravityScale==0f)
        {
            // Never probe behind the actual requested launch origin. The engine
            // spawn code verifies that origin within two units. No historic
            // per-tick positions are sampled: this is a bounded estimate.
            float travelled=Vector3.Dot(hit.Position-b.LaunchPosition,direction);
            if(!float.IsFinite(travelled))return null;
            back=Math.Clamp(travelled,0f,length);
        }
        SetVector(traceStart,hit.Position-direction*back);
        SetVector(traceEnd,hit.Position+direction*length);
        return Trace.TraceHullShape(traceStart,traceEnd,hullMin,hullMax,shooter,traceOptions);
    }
    private bool TryRefineWorldContact(NativeBallContacts.Contact hit,TraceResult trace,Ball b,float dt,out NativeBallContacts.Contact refined)
    {
        refined=hit;
        bool didHit=trace.DidHit()&&!trace.IsAllSolid;
        var target=didHit?trace.HitEntity():null;
        string name=target is {IsValid:true}?target.DesignerName:"none";
        Vector3 point=didHit?To3(trace.EndPos):hit.Position;
        Vector3 delta=point-hit.Position;
        float distance=delta.Length();
        Vector3 velocity=ContactProbeVelocity(hit,b);
        bool forwardValid=PaintVisualGeometry.Finite(velocity)&&velocity.LengthSquared()>1f;
        var direction=forwardValid?Vector3.Normalize(velocity):Vector3.Zero;
        float ahead=forwardValid?Vector3.Dot(delta,direction):float.PositiveInfinity;
        bool valid=didHit&&PaintVisualGeometry.Finite(point)&&float.IsFinite(trace.Fraction)&&trace.Fraction>0f&&trace.Fraction<=1f&&forwardValid;
        bool near=valid&&distance<=cfg.Radius+1f&&ahead<=0.25f;
        // The hull trace must return its first hit. A wall before the prop,
        // an all-solid result or any hit ahead of the contact is not recovered.
        // A straight-line estimate is NOT proof of the previous engine position.
        // Therefore restrict the extension to physics props, one tick backwards,
        // and the verified launch corridor. Never refine to players or other props.
        float step=velocity.Length()*dt;
        float lateral=(delta-direction*ahead).Length();
        var fromLaunch=point-b.LaunchPosition;
        float alongLaunch=Vector3.Dot(fromLaunch,direction);
        float pathError=(fromLaunch-direction*alongLaunch).Length();
        bool swept=valid&&!near&&nativeGravityScale==0f&&IsPhysicalContactClass(name)&&
            float.IsFinite(step)&&step>0f&&ahead<=0f&&ahead>=-step&&distance<=step+cfg.Radius&&
            lateral<=cfg.Radius+1f&&alongLaunch>=0f&&pathError<=cfg.Radius+2f;
        bool accepted=(near||swept)&&target is {IsValid:true}&&NativeHit.IsMapDamageClass(name);
        bool eligible=false;
        if(accepted)
        {
            uint handle=target!.EntityHandle.Raw;
            var prop=new CHandle<CBaseEntity>(handle).Value;
            if(prop is {IsValid:true}&&prop.EntityHandle.Raw==handle&&prop.DesignerName==name)
            {
                eligible=prop.TakesDamage&&prop.Health>0;
            }
            accepted=eligible;
            if(accepted)refined=new NativeBallContacts.Contact(handle,name,point,hit.Velocity,hit.Event);
        }
        return accepted;
    }
    private void PaintNativeContact(NativeBallContacts.Contact hit,Ball b,CCSPlayerPawn shooter,float now,float dt,TraceResult? existing,bool alreadyProbed)
    {
        // World-contact refinement and paint share the same query. Never retry
        // a rejected trace and never perform a second hit/damage from paint.
        var probe=alreadyProbed?existing:ProbeNativeContact(hit,b,shooter,dt);
        if(probe is not {} trace)return;
        bool didHit=trace.DidHit()&&!trace.IsAllSolid;
        var target=didHit?trace.HitEntity():null;
        bool same=didHit && ((target is {IsValid:true} && target.EntityHandle.Raw==hit.Other) ||
            (hit.Designer=="worldent" && (target==null || !target.IsValid || target.DesignerName=="worldent")));
        if(!same)return;
        TryAddSplash(To3(trace.EndPos),trace.HasExactHitPoint?To3(trace.HitPoint):null,To3(trace.Normal),b.Color,now);
    }
    private void TryAddSplash(Vector3 point,Vector3? contact,Vector3 normal,Color color,float now)
    {
        try { AddSplash(point,contact,normal,color,now); }
        catch(Exception e)
        {
            // Optional cosmetics must not disable gameplay because a managed spawn failed.
            splashWarningLogged=true;
            while(splashes.TryDequeue(out var old)) RemoveSplash(old);
            Logger.LogWarning(e,"Paintball splashes disabled until next map; projectiles remain active");
        }
    }
    private void AddSplash(Vector3 point,Vector3? contact,Vector3 normal,Color color,float now)
    {
        if(!live || cfg.MaxSplashes==0 || !PaintVisualGeometry.TrySurface(point,contact,normal,cfg.Radius,out var surface))return;
        int epoch=generation;
        // Bound both impact groups and the total number of visual entities. No timers per mark.
        while(splashes.Count>0 && live && epoch==generation && pendingCleanup.Count==0 && !cleanupIdentityLost &&
            (splashes.Count>=cfg.MaxSplashes || splashEntityCount+MarksPerSplash>SplashEntityBudget))
            RemoveSplash(splashes.Dequeue());
        if(!live||epoch!=generation||pendingCleanup.Count!=0||cleanupIdentityLost)return;
        CPointWorldText? main=null, a=null, b=null, c=null;
        bool committed=false;
        var angles=new QAngle(surface.Pitch,surface.Yaw,surface.Roll);
        try
        {
            main=CreateDisc(surface.Center,color,cfg.SplashDiameter,angles)
                ?? throw new InvalidOperationException("Splash entity unavailable");
            if(!live||epoch!=generation)return;
            // Vary the asymmetric pattern once per impact, never during rendering.
            float phase=Random.Shared.NextSingle()*MathF.Tau;
            a=CreateDroplet(surface,color,angles,phase,0);
            if(!live||epoch!=generation)return;
            b=CreateDroplet(surface,color,angles,phase,1);
            if(!live||epoch!=generation)return;
            c=CreateDroplet(surface,color,angles,phase,2);
            if(!live||epoch!=generation)return;
            // Mode 1: retain until round boundary (or entity budget eviction).
            // Mode 2: additionally expire at the configured age.
            float expires=cfg.SplashCleanupMode==2 ? now+cfg.SplashLifetime : float.PositiveInfinity;
            splashes.Enqueue(new Splash(main,a,b,c,expires));
            splashEntityCount+=MarksPerSplash;
            committed=true;
        }
        finally
        {
            // A partial group must not survive a round transition or exception.
            if(!committed) { RemoveSafely(main); RemoveSafely(a); RemoveSafely(b); RemoveSafely(c); }
        }
    }
    private CPointWorldText CreateDroplet(PaintVisualGeometry.Surface surface,Color color,QAngle angles,float phase,int index)
    {
        float angle=phase+index*2.0943951f+(Random.Shared.NextSingle()-0.5f)*0.9f;
        float diameter=cfg.SplashDiameter*(0.20f+0.28f*Random.Shared.NextSingle());
        float distance=(cfg.SplashDiameter+diameter)*0.5f
            -diameter*(0.35f+0.30f*Random.Shared.NextSingle());
        var (sin,cos)=MathF.SinCos(angle);
        var center=surface.Center+surface.Tangent*(cos*distance)+surface.Bitangent*(sin*distance);
        return CreateDisc(center,color,diameter,angles)
            ?? throw new InvalidOperationException("Splash droplet entity unavailable");
    }
    private void RemoveSplash(Splash splash)
    {
        // Group has already been dequeued. Attempt every mark, even after
        // a managed removal error; the map can still contain an orphan.
        splashEntityCount-=MarksPerSplash;
        RemoveSafely(splash.Main); RemoveSafely(splash.A);
        RemoveSafely(splash.B); RemoveSafely(splash.C);
    }
    // Initialize the same glyph/renderer path as real splashes, once per map.
    // Temporary entity is never added to the splash queue and is removed before live=true.
    // A cold-start cost may move to this callback; recurring spawn cost is not eliminated.
    private void WarmSplashRenderer()
    {
        if(splashWarmupAttempted || !cfg.Splashes || cfg.MaxSplashes==0)return;
        splashWarmupAttempted=true;
        long start=System.Diagnostics.Stopwatch.GetTimestamp();
        CPointWorldText? sample=null;
        bool success=false;
        try
        {
            sample=CreateDisc(Vector3.Zero,Color.White,cfg.SplashDiameter,new QAngle(0f,0f,0f));
            success=sample is {IsValid:true};
        }
        catch(Exception e) { Logger.LogWarning(e,"Paintball: splash renderer warmup failed; normal splash path retained"); }
        finally
        {
            RemoveSafely(sample);
            Logger.LogInformation("Paintball: splash warmup; phase={Phase}; elapsed_ms={Elapsed:F2}; success={Success}",
                warmupPhase,System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                success && pendingCleanup.Count==0 && !cleanupIdentityLost);
        }
    }
    // Warm up the exact model creation path once per map, before play resumes.
    // This is a synchronous engine operation: do not call it on a worker thread.
    // The temporary render-only entity is removed in the same callback.
    private void WarmBallModel()
    {
        if(ballWarmupAttempted || !ballModelPrecached)return;
        ballWarmupAttempted=true;
        var start=System.Diagnostics.Stopwatch.GetTimestamp();
        CDynamicProp? sample=null;
        try
        {
            if(cfg.Gravity>0f)
            {
                var gravity=ConVar<float>.Find("sv_gravity")?.Value ?? 0f;
                if(!float.IsFinite(gravity)||gravity<=0f)
                    throw new InvalidOperationException("Native gravity unavailable");
                nativeGravityScale=cfg.Gravity/gravity;
            }
            NativeFlightLaunch.Prepare();
            Logger.LogInformation("Paintball: native movement functions resolved; SetMoveType=resolved; SetAbsVelocity=resolved; no flight teleport; compatibility still experimental");
            sample=BallModelVisual.Create(Vector3.Zero,Vector3.Zero,nativeGravityScale,Color.White,cfg.VisualDiameter,cfg.ModelPath,cfg.ModelBaseDiameter,RemoveSafely);
            nativeContacts.Prepare(sample);
            Logger.LogInformation("Paintball native contact hooks prepared (StartTouch/Touch); flight_traces=0");
            Logger.LogInformation("Paintball: warmup native launch accepted; designerName={Designer}; mode={Mode}; zero-velocity probe, actual flight not yet verified",sample.DesignerName,sample.ActualMoveType);
        }
        catch(Exception e)
        {
            // Avoid repeating a failed model initialization on every shot.
            ballModelPrecached=false; modelWarningLogged=true;
            Logger.LogWarning(e,"Paintball: model warmup failed; no flying visuals until next map; no teleport fallback");
        }
        finally
        {
            RemoveSafely(sample);
            Logger.LogInformation("Paintball: model warmup; phase={Phase}; elapsed_ms={Elapsed:F2}; success={Success}",
                warmupPhase,System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                sample!=null && ballModelPrecached && nativeContacts.Prepared && pendingCleanup.Count==0 && !cleanupIdentityLost);
        }
    }
    // Wall-oriented glyph used only for the existing paint splash.
    private CPointWorldText? CreateDisc(Vector3 position,Color color,float diameter,QAngle angles)
    {

        var e=Utilities.CreateEntityByName<CPointWorldText>("point_worldtext");

        if(e==null||!e.IsValid)return null;
        try
        {
            e.MessageText="●";
            e.FontName="Arial Black";
            e.FontSize=64f;
            e.WorldUnitsPerPx=diameter/64f;
            e.Color=color;
            e.Enabled=true;
            e.Fullbright=false;
            e.DrawBackground=false;
            e.DepthOffset=0f;
            e.JustifyHorizontal=PointWorldTextJustifyHorizontal_t.POINT_WORLD_TEXT_JUSTIFY_HORIZONTAL_CENTER;
            e.JustifyVertical=PointWorldTextJustifyVertical_t.POINT_WORLD_TEXT_JUSTIFY_VERTICAL_CENTER;
            e.ReorientMode=PointWorldTextReorientMode_t.POINT_WORLD_TEXT_REORIENT_NONE;

            var origin=ToV(position);
            e.Teleport(origin,angles,null);

            e.DispatchSpawn();

            if(!e.IsValid)return null;
            // Preserve explicit world orientation even if spawn reinitializes transform.
            e.Teleport(origin,angles,null);
            return e;
        }
        catch { RemoveSafely(e);throw; }
    }
    private static Vector3 To3(V p)=>new(p.X,p.Y,p.Z);
    private static V ToV(Vector3 p)=>new(p.X,p.Y,p.Z);
    private static void SetVector(V dest,Vector3 p){dest.X=p.X;dest.Y=p.Y;dest.Z=p.Z;}
    private static void Remove(CBaseEntity? e){if(e is {IsValid:true})e.Remove();}
    private bool cleanupWarningLogged;
    private void RemoveSafely(CBaseEntity? entity)
    {
        uint? handle=null;
        try
        {
            if(entity==null)return;
            nativeContacts.Forget(entity);
            if(!entity.IsValid)return;
            handle=entity.EntityHandle.Raw;
            Remove(entity);
            pendingCleanup.Remove(handle.Value);
        }
        catch(Exception e)
        {
            if(handle is uint raw) pendingCleanup.Add(raw);
            else cleanupIdentityLost=true;
            if(!cleanupWarningLogged) Logger.LogWarning(e,"Paintball cleanup failed; retry scheduled if handle is available");
            cleanupWarningLogged=true;
        }
    }
    private void RemoveRetiredBall(uint raw)
    {
        try
        {
            var entity=new CHandle<CBaseEntity>(raw).Value;
            if(entity is {IsValid:true} && entity.EntityHandle.Raw==raw)RemoveSafely(entity);
        }
        catch(Exception e)
        {
            pendingCleanup.Add(raw);
            if(!cleanupWarningLogged)Logger.LogWarning(e,"Paintball retired impact source cleanup failed; retry scheduled");
            cleanupWarningLogged=true;
        }
    }
    private bool cleanupIdentityLost;
    private void RetryCleanup()
    {
        if(pendingCleanup.Count==0)return;
        // Snapshot only on exceptional path; RemoveSafely may mutate the set.
        foreach(uint handle in pendingCleanup.ToArray())
        {
            try
            {
                var entity=new CHandle<CBaseEntity>(handle).Value;
                if(entity is not {IsValid:true} || entity.EntityHandle.Raw!=handle)
                { pendingCleanup.Remove(handle); continue; }
                RemoveSafely(entity);
            }
            catch(Exception e)
            {
                if(!cleanupWarningLogged) Logger.LogWarning(e,"Paintball cleanup retry failed");
                cleanupWarningLogged=true;
            }
        }
    }
    private void LogNativeDamage(bool applied,byte attackerTeam,byte victimTeam)
    {
        if(!nativeHit.HasResult)return;
        if(applied && !nativeHitRouteLogged)
        {
            nativeHitRouteLogged=true;
            Logger.LogInformation("Paintball native damage: {Route}; attacker_team={AttackerTeam}; victim_team={VictimTeam}; counters require live verification",nativeHit.ConfirmedRoute,attackerTeam,victimTeam);
        }
        else if(!applied && !nativeHitNoChangeLogged)
        {
            nativeHitNoChangeLogged=true;
            Logger.LogWarning("Paintball native damage: {Route}; attacker_team={AttackerTeam}; victim_team={VictimTeam}; no HP decrease observed, no retry",nativeHit.ConfirmedRoute,attackerTeam,victimTeam);
        }
    }
    private void Drop(LinkedListNode<Ball> node,Vector3? contact=null)
    {
        var ball=node.Value;
        balls.Remove(node); // detach before engine call (which may trigger callbacks)
        RecycleNode(node);
        // Remove from flight/contact tracking before stopping native movement.
        // A retired source is never used for damage or collision again.
        nativeContacts.Forget(ball.ModelPointer,ball.ModelHandle);
        if(ball.ImpactSound>=0 && contact is {} position && ball.Visual is {IsValid:true} visual &&
            visual.EntityHandle.Raw==ball.ModelHandle && impactAudio!=null &&
            impactAudio.TryRetire(visual.As<CDynamicProp>(),ball.ModelHandle,ball.ImpactSound,position))
            ball.Visual=null; // ownership transferred; queue clears it after playback
        else RemoveBallVisual(ball);
        if(pendingCleanup.Count!=0 || cleanupIdentityLost)
            throw new InvalidOperationException("Paintball visual cleanup pending");
    }
    private void RemoveBallVisual(Ball ball)
    {
        var visual=ball.Visual;
        ball.Visual=null;
        nativeContacts.Forget(ball.ModelPointer,ball.ModelHandle);
        try
        {
            // Resolve the original serial-bearing handle rather than trusting a
            // stale wrapper. Do not remove a recycled entity.
            if(visual is {IsValid:true} && visual.EntityHandle.Raw==ball.ModelHandle)
                RemoveSafely(visual);
            else if(new CHandle<CBaseEntity>(ball.ModelHandle).Value is {IsValid:true} original && original.EntityHandle.Raw==ball.ModelHandle)
                RemoveSafely(original);
        }
        catch(Exception e)
        {
            pendingCleanup.Add(ball.ModelHandle);
            if(!cleanupWarningLogged)Logger.LogWarning(e,"Paintball projectile cleanup failed; retry scheduled");
            cleanupWarningLogged=true;
        }
    }
    private void RecycleNode(LinkedListNode<Ball> node)
    {
        // Clear references to the retired ball and entity before pooling.
        node.Value=null!;
        if(freeBallNodes.Count<cfg.MaxBalls)freeBallNodes.Push(node);
    }
    private void Clear(bool clearAudio=true)
    {
        generation++;
        ClearGrenadeBurst();
        if(clearAudio)impactAudio?.Clear();
        while(balls.First is {} node)
        {
            var ball=node.Value;
            balls.RemoveFirst();
            RecycleNode(node);
            RemoveBallVisual(ball);
        }
        while(splashes.TryDequeue(out var splash)) RemoveSplash(splash);
        splashEntityCount=0;
        nativeContacts.Clear();
    }
}

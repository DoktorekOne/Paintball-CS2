using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Paintball;

internal sealed record Settings
{
    // Gameplay settings exposed in paintball.cfg.
    public bool Enabled { get; init; } = true;
    public int Damage { get; init; } = 100;
    public float Speed { get; init; } = 2000f;
    public float Gravity { get; init; }
    public float Lifetime { get; init; } = 15f;
    public bool FriendlyFire { get; init; }
    public int BallColorMode { get; init; } = 1;
    public Color TColor { get; init; } = Color.FromArgb(255,65,65);
    public Color CtColor { get; init; } = Color.FromArgb(65,160,255);
    public float VisualDiameter { get; init; } = 1.5f;
    public bool Splashes { get; init; } = true;
    public float SplashDiameter { get; init; } = 9f;
    public int SplashCleanupMode { get; init; } = 1;
    public float SplashLifetime { get; init; } = 8f;
    public int MaxSplashes { get; init; } = 48;
    public bool GrenadeSuppressNativeEffects { get; init; } = false;
    public bool GrenadeTestAutoGive { get; init; } = false;
    public bool GrenadePaintEnabled { get; init; } = true;
    public bool GrenadeBurstEnabled { get; init; } = true;
    public float GrenadePaintRadius { get; init; } = 120f;
    public int GrenadePaintMaxSplashes { get; init; } = 6;
    private const ulong DefaultWorkshopId = 3866819232UL;
    private const string DefaultAudioPrefix = "NocnyRajd.Paintball"; // Legacy asset identifier; not the plugin name.
    public ulong WorkshopId { get; init; } = DefaultWorkshopId;
    public bool WorkshopAutoUpdate { get; init; } = false;
    public string AudioPrefix { get; init; } = DefaultAudioPrefix;
    public bool ShotAudio { get; init; } = true;
    public float ShotSoundVolume { get; init; } = 1f;
    public bool ImpactAudio { get; init; } = true;
    public float ImpactSoundVolume { get; init; } = 1f;

    // Fixed to the accepted gameplay profile; not administrator tuning knobs.
    public float Radius => 1.5f;
    public int MaxBalls => 256;
    public string Weapon => "weapon_mp7";
    public bool SuppressNativeFireEffects => true;
    public string ModelPath => BallModelVisual.DefaultModelPath;
    public float ModelBaseDiameter => 16f;
    public float ShotSoundPitch => 0f;
    public bool WorkshopEnabled => WorkshopId != 0;
    public bool ShotSoundEnabled => WorkshopEnabled && ShotAudio;
    public bool ImpactSoundEnabled => WorkshopEnabled && ImpactAudio;
    public string ShotSoundEvent => AudioPrefix + ".Shot";
    public string AudioResourceDirectory => "sounds/" + AudioPrefix.ToLowerInvariant().Replace('.', '/');

    private static readonly HashSet<string> Supported = new(StringComparer.OrdinalIgnoreCase)
    {
        "pb_enabled", "pb_ball_damage", "pb_ball_speed", "pb_ball_gravity", "pb_ball_lifetime",
        "pb_friendly_fire", "pb_ball_color_mode", "pb_color_t", "pb_color_ct", "pb_ball_visual_diameter",
        "pb_splashes", "pb_splash_diameter", "pb_splash_cleanup_mode", "pb_splash_lifetime", "pb_max_splashes",
        "pb_grenade_suppress_native_effects", "pb_grenade_test_auto_give", "pb_grenade_paint_enabled", "pb_grenade_paint_radius", "pb_grenade_paint_max_splashes", "pb_grenade_burst_enabled",
        "pb_workshop_id", "pb_workshop_auto_update", "pb_audio_prefix", "pb_shot_sound_enabled", "pb_shot_sound_volume",
        "pb_impact_sound_enabled", "pb_impact_sound_volume"
    };

    public static Settings Load(string path)
    {
        var values = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        int lineNo = 0;
        foreach (var raw in File.ReadLines(path))
        {
            lineNo++;
            var line = raw.Split("//",2,StringSplitOptions.None)[0].Trim();
            if (line.Length == 0) continue;
            int sep = line.IndexOfAny(new[]{' ','\t'});
            if (sep < 1) throw new FormatException($"CFG line {lineNo}: missing value");
            var key = line[..sep]; var val = line[sep..].Trim().Trim('"');
            if (!Supported.Contains(key) || !values.TryAdd(key,val))
                throw new FormatException($"CFG line {lineNo}: unknown or duplicate key {key}; use the current paintball.cfg");
        }
        string S(string k,string v)=>values.GetValueOrDefault(k,v);
        bool B(string k,bool v)=>S(k,v?"1":"0") switch {"1"=>true,"0"=>false,_=>throw new FormatException(k)};
        float F(string k,float v,float lo,float hi) { var x=float.Parse(S(k,v.ToString(CultureInfo.InvariantCulture)),CultureInfo.InvariantCulture); return float.IsFinite(x)&&x>=lo&&x<=hi?x:throw new FormatException(k); }
        int I(string k,int v,int lo,int hi) { var x=int.Parse(S(k,v.ToString(CultureInfo.InvariantCulture)),CultureInfo.InvariantCulture); return x>=lo&&x<=hi?x:throw new FormatException(k); }
        Color C(string k,string v) { var p=S(k,v).Split(' ',StringSplitOptions.RemoveEmptyEntries); if(p.Length!=3)throw new FormatException(k);return Color.FromArgb(255,byte.Parse(p[0]),byte.Parse(p[1]),byte.Parse(p[2])); }
        if(!ulong.TryParse(S("pb_workshop_id",DefaultWorkshopId.ToString(CultureInfo.InvariantCulture)),NumberStyles.None,CultureInfo.InvariantCulture,out ulong workshopId))
            throw new FormatException("pb_workshop_id: use 0 or a positive Workshop ID");
        string prefix=S("pb_audio_prefix",DefaultAudioPrefix);
        if(prefix.Length>96 || !Regex.IsMatch(prefix,@"\A[A-Za-z0-9_]+(?:\.[A-Za-z0-9_]+)*\z"))
            throw new FormatException("pb_audio_prefix: use dot-separated event namespace segments");
        return new Settings
        {
            Enabled=B("pb_enabled",true), Damage=I("pb_ball_damage",100,1,10000),
            Speed=F("pb_ball_speed",2000,100,10000), Gravity=F("pb_ball_gravity",0,0,3000),
            Lifetime=F("pb_ball_lifetime",15f,0.1f,30), FriendlyFire=B("pb_friendly_fire",false),
            BallColorMode=I("pb_ball_color_mode",1,1,2), TColor=C("pb_color_t","255 65 65"), CtColor=C("pb_color_ct","65 160 255"),
            VisualDiameter=F("pb_ball_visual_diameter",1.5f,0.5f,12),
            Splashes=B("pb_splashes",true), SplashDiameter=F("pb_splash_diameter",9f,2,24),
            SplashCleanupMode=I("pb_splash_cleanup_mode",1,1,2), SplashLifetime=F("pb_splash_lifetime",8f,0.1f,30),
            MaxSplashes=I("pb_max_splashes",48,0,48),
            GrenadeSuppressNativeEffects=B("pb_grenade_suppress_native_effects",false),
            GrenadeTestAutoGive=B("pb_grenade_test_auto_give",false),
            GrenadePaintEnabled=B("pb_grenade_paint_enabled",true),
            GrenadeBurstEnabled=B("pb_grenade_burst_enabled",true),
            GrenadePaintRadius=F("pb_grenade_paint_radius",120f,24f,240f),
            GrenadePaintMaxSplashes=I("pb_grenade_paint_max_splashes",6,1,6),
            WorkshopId=workshopId, WorkshopAutoUpdate=B("pb_workshop_auto_update",false), AudioPrefix=prefix,
            ShotAudio=B("pb_shot_sound_enabled",true), ShotSoundVolume=F("pb_shot_sound_volume",1f,0f,1f),
            ImpactAudio=B("pb_impact_sound_enabled",true), ImpactSoundVolume=F("pb_impact_sound_volume",1f,0f,1f)
        };
    }
}

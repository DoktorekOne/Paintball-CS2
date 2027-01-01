using System.Drawing;
using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Memory;

namespace Paintball;

// Native flight experiment: the stock 3D model receives initial movement state once.
// Live projectiles use engine-solid models and Touch events. The non-solid probe is used only for safe map initialization.
internal static class BallModelVisual
{
    internal const string DefaultModelPath = "models/dev/sphere.vmdl";

    internal static CDynamicProp Create(Vector3 position, Vector3 velocity, float gravityScale, Color color, float diameter, string modelPath, float modelBaseDiameter, Action<CBaseEntity?> cleanup, uint? owner=null, float radius=0, Action<CDynamicProp,uint>? track=null)
    {
        var prop = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic_override");
        if(prop is not { IsValid: true }) throw new InvalidOperationException("Could not allocate ball model");
        try
        {
            float scale = diameter / modelBaseDiameter;
            using var kv = new CEntityKeyValues();
            kv.SetString("model", modelPath);
            // Paintball: supply the model once, via DispatchSpawn keyvalues.
            // Calling SetModel on an unspawned entity triggered SetupModel /
            // EF_IN_STAGING_LIST assertions on the Linux test server.
            bool solid=owner.HasValue;
            prop.CreateNonSolid = !solid;
            if(owner is uint ownerHandle)prop.OwnerEntity.Raw=ownerHandle;
            // Collision settings applied at spawn; the override prop is retained.
            kv.SetInt("solid", solid ? 2 : 0);
            // prop_dynamic FGD: 256 = Start with collision disabled.
            kv.SetInt("spawnflags", 256);
            prop.Spawnflags = 256u;
            kv.SetInt("disableshadows", 1);
            kv.SetInt("glowstate", 0);
            kv.SetInt("object_culling", 2);
            kv.SetInt("renderamt", 255);
            kv.SetFloat("fademindist", -1f);
            kv.SetFloat("fademaxdist", 0f);
            kv.SetBool("CreateNavObstacle", false);
            kv.SetBool("AnimateOnServer", false);
            kv.SetBool("use_animgraph", false);
            kv.SetColor("rendercolor", color);
            kv.SetFloat("scale", scale);
            kv.SetVector("origin", position.X, position.Y, position.Z);
            prop.DispatchSpawn(kv);
            if(!prop.IsValid) throw new InvalidOperationException("Stock ball model was rejected at spawn");
            if(!solid)
            {
                prop.AcceptInput("SetEnableCollisions", null, null, "0");
                prop.AcceptInput("DisableCollision");
            }
            prop.AcceptInput("SetEnableBreaking", null, null, "0");
            // Paintball: the native inputs did not update the collision schema on the
            // test server. Set the visual prop's own fields explicitly, never a
            // player's or a map object's. This is a runtime experiment: schema
            // state alone is not proof that the physics broadphase was updated.
            if(!solid)MakeRenderOnly(prop);
            var node = prop.CBodyComponent?.SceneNode ?? throw new InvalidOperationException("Ball scene node missing");
            node.Scale = scale;
            prop.Render = Color.FromArgb(255,color.R,color.G,color.B);
            prop.RenderMode = RenderMode_t.kRenderNormal;
            prop.ObjectCulling = 2;
            prop.FadeMinDist = -1f;
            prop.FadeMaxDist = 0f;
            Utilities.SetStateChanged(prop, "CBaseModelEntity", "m_clrRender");
            Utilities.SetStateChanged(prop, "CBaseModelEntity", "m_nRenderMode");
            Utilities.SetStateChanged(prop, "CBaseEntity", "m_CBodyComponent");
            // DispatchSpawn placed the model via origin. Do not call Teleport, even once.
            if(prop.AbsOrigin is not {} actual ||
               Vector3.DistanceSquared(new Vector3(actual.X,actual.Y,actual.Z),position)>4f)
                throw new InvalidOperationException("Paintball native model did not spawn at requested origin");
            if(solid)
            {
                track?.Invoke(prop,owner.GetValueOrDefault());
                ConfigureSolid(prop,owner.GetValueOrDefault(),radius);
            }
            StartNativeFlight(prop,velocity,gravityScale);
            if(!solid)VerifyRenderOnly(prop);
            var modelName = node.GetSkeletonInstance().ModelState.ModelName;
            if(!string.Equals(modelName, modelPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Paintball model name mismatch after DispatchSpawn: {modelName}");
            return prop;
        }
        catch
        {
            cleanup(prop);
            throw;
        }
    }

    // Paintball: call engine movement setters rather than only modifying schema fields.
    // Field readback alone does not prove that the engine started moving the model.
    // The engine owns movement and collision.
    private static void StartNativeFlight(CDynamicProp prop,Vector3 velocity,float gravityScale)
    {
        if(!PaintVisualGeometry.Finite(velocity)||!float.IsFinite(gravityScale)||gravityScale<0)
            throw new InvalidOperationException("Invalid native flight parameters");
        var mode=gravityScale==0f ? MoveType_t.MOVETYPE_FLY : MoveType_t.MOVETYPE_FLYGRAVITY;
        prop.GravityScale=gravityScale;
        prop.ActualGravityScale=gravityScale;
        prop.GravityDisabled=gravityScale==0f;
        prop.GravityActuallyDisabled=gravityScale==0f;
        // Do NOT pre-write MoveType/ActualMoveType: the actual engine setter
        // could early-out and skip updating its movement registration.
        NativeFlightLaunch.Start(prop,mode,velocity);
        if(!prop.IsValid) throw new InvalidOperationException("Paintball model invalid after native launch");
        if(prop.MoveType!=mode || prop.ActualMoveType!=mode)
            throw new InvalidOperationException($"Paintball native engine move type rejected: requested={mode}; moveType={prop.MoveType}; actual={prop.ActualMoveType}");
        var absolute=prop.AbsVelocity;
        var actual=new Vector3(absolute.X,absolute.Y,absolute.Z);
        if(!PaintVisualGeometry.Finite(actual) || Vector3.DistanceSquared(actual,velocity)>1f)
            throw new InvalidOperationException($"Paintball native engine velocity rejected: requested={velocity}; actual={actual}");
    }

    // Existing projectile, not a new sound entity. Disable the native collision
    // registration before stopping it, so it cannot block or damage anything.
    internal static void FreezeForImpactAudio(CDynamicProp prop,Vector3 contact)
    {
        if(!prop.IsValid||!PaintVisualGeometry.Finite(contact))throw new InvalidOperationException("Invalid impact source");
        prop.AcceptInput("SetEnableCollisions",null,null,"0");
        prop.AcceptInput("DisableCollision");
        MakeRenderOnly(prop);
        NativeBallContacts.RefreshCollisionRules(prop);
        VerifyRenderOnly(prop);
        NativeFlightLaunch.StopForImpact(prop);
        if(prop.AbsOrigin is not {} actual || !float.IsFinite(actual.X)||!float.IsFinite(actual.Y)||!float.IsFinite(actual.Z))
            throw new InvalidOperationException("Missing or invalid impact origin");
        // Physics can advance after StartTouch before the managed contact pass.
        // One correction AFTER impact only; no teleport during the flight.
        if(Vector3.DistanceSquared(new Vector3(actual.X,actual.Y,actual.Z),contact)>1f)
            prop.Teleport(contact,null,Vector3.Zero);
        if(prop.AbsOrigin is not {} at || !float.IsFinite(at.X)||!float.IsFinite(at.Y)||!float.IsFinite(at.Z)||
            Vector3.DistanceSquared(new Vector3(at.X,at.Y,at.Z),contact)>1f)
            throw new InvalidOperationException("Impact origin readback mismatch");
        VerifyRenderOnly(prop);
        if(prop.ActualMoveType!=MoveType_t.MOVETYPE_NONE)throw new InvalidOperationException("Impact source movement changed");
        // Paintball: the CSS API exposes Normal, TransAlpha and None only.
        // Retain a nonzero model scale and alpha for the existing sound source.
        // Shrink only AFTER native contact and collision shutdown. Flight is unchanged.
        var node=prop.CBodyComponent?.SceneNode ?? throw new InvalidOperationException("Impact scene node missing");
        if(!float.IsFinite(node.Scale)||node.Scale<=0f)
            throw new InvalidOperationException("Invalid impact model scale");
        node.Scale=MathF.Min(node.Scale,ImpactModelScale);
        Utilities.SetStateChanged(prop,"CBaseEntity","m_CBodyComponent");
        var render=prop.Render;
        prop.RenderMode=RenderMode_t.kRenderTransAlpha;
        prop.AcceptInput("Alpha",null,null,"1");
        prop.Render=Color.FromArgb(1,render.R,render.G,render.B);
        Utilities.SetStateChanged(prop,"CBaseModelEntity","m_clrRender");
        Utilities.SetStateChanged(prop,"CBaseModelEntity","m_nRenderMode");
        if(!HasImpactRenderState(prop))
            throw new InvalidOperationException("Impact model reduced render fields not accepted");
    }

    private const float ImpactModelScale=0.0001f;
    // Server readback is not proof of client invisibility or audio position.
    internal static bool HasImpactRenderState(CDynamicProp prop) =>
        prop.RenderMode==RenderMode_t.kRenderTransAlpha && prop.Render.A==1 &&
        prop.CBodyComponent?.SceneNode is {} node && float.IsFinite(node.Scale) &&
        node.Scale>0f && node.Scale<=ImpactModelScale;

    private static void ConfigureSolid(CDynamicProp prop,uint owner,float radius)
    {
        if(!float.IsFinite(radius)||radius<=0)throw new InvalidOperationException("Invalid collision radius");
        prop.OwnerEntity.Raw=owner;
        prop.TakesDamage=false;
        var c=prop.Collision;
        c.CollisionGroup=16;
        c.CollisionAttribute.CollisionGroup=16;
        prop.AcceptInput("SetEnableCollisions",null,null,"1");
        prop.AcceptInput("EnableCollision");
        c.SolidType=SolidType_t.SOLID_BBOX;
        c.SolidFlags=(byte)(c.SolidFlags & ~0x04);
        // Projectile group documented by CounterStrikeSharp; only our own prop.
        c.CollisionGroup=16;
        c.CollisionAttribute.CollisionGroup=16;
        // Same engine interaction layers as the previously used hull query.
        // Keep the solid prop's own InteractsAs and other spawn defaults.
        c.CollisionAttribute.InteractsWith=(ulong)(Contents.Solid|Contents.WorldGeometry|Contents.StaticLevel|Contents.Player|Contents.Hitbox|Contents.Window|Contents.PhysicsProp|Contents.CsgoMoveable|Contents.Debris);
        c.Mins.X=c.Mins.Y=c.Mins.Z=-radius;
        c.Maxs.X=c.Maxs.Y=c.Maxs.Z=radius;
        NativeBallContacts.RefreshCollisionRules(prop);
        NotifyCollisionLeaves(prop, renderOnly:false);
        if(c.SolidType!=SolidType_t.SOLID_BBOX || (c.SolidFlags&0x04)!=0 ||
            c.CollisionGroup!=16 || c.CollisionAttribute.CollisionGroup!=16 || prop.OwnerEntity.Raw!=owner ||
            c.CollisionAttribute.InteractsAs==0 || c.CollisionAttribute.InteractsWith==0)
            throw new InvalidOperationException("Paintball solid projectile settings rejected");
    }

    private static void MakeRenderOnly(CDynamicProp prop)
    {
        var collision = prop.Collision;
        collision.SolidType = SolidType_t.SOLID_NONE;
        collision.SolidFlags = (byte)(collision.SolidFlags | 0x04);
        collision.EnablePhysics = 0;
        // COLLISION_GROUP_NEVER (1), including the VPhysics filter attributes.
        collision.CollisionGroup = 1;
        var attribute = collision.CollisionAttribute;
        attribute.CollisionGroup = 1;
        attribute.InteractsAs = 0;
        attribute.InteractsWith = 0;
        NotifyCollisionLeaves(prop, renderOnly:true);
    }

    // Paintball: m_Collision is an embedded structure, not a serialized leaf.
    // The live server reported its base offset (2248) as unresolvable. Notify
    // only the leaves actually changed, using relative offsets from the loaded
    // engine schema. No Linux build-specific offsets are hard-coded.
    private static int[]? solidCollisionLeaves;
    private static int[]? renderOnlyCollisionLeaves;

    private static void NotifyCollisionLeaves(CDynamicProp prop,bool renderOnly)
    {
        var offsets=renderOnly
            ? (renderOnlyCollisionLeaves ??= ResolveCollisionLeaves(true))
            : (solidCollisionLeaves ??= ResolveCollisionLeaves(false));
        foreach(int offset in offsets)
            Utilities.SetStateChanged(prop,"CBaseModelEntity","m_Collision",offset);
    }

    private static int[] ResolveCollisionLeaves(bool renderOnly)
    {
        const string collision="CCollisionProperty";
        const string attribute="VPhysicsCollisionAttribute_t";
        int size=Schema.GetClassSize(collision);
        int attrSize=Schema.GetClassSize(attribute);
        int attr=Schema.GetSchemaOffset(collision,"m_collisionAttribute");
        if(size<=0||attrSize<=0||attr<=0||attr+attrSize>size)
            throw new InvalidOperationException("Paintball invalid embedded collision schema");
        int C(string name)
        {
            int offset=Schema.GetSchemaOffset(collision,name);
            if(offset<=0||offset>=size)
                throw new InvalidOperationException($"Paintball invalid collision leaf: {name}");
            return offset;
        }
        int A(string name)
        {
            int offset=Schema.GetSchemaOffset(attribute,name);
            // InteractsAs may legitimately be the first member (offset zero).
            // A zero lookup for any other member is rejected, not sent.
            if(offset<0||offset>=attrSize||
               (offset==0&&(name!="m_nInteractsAs"||!Schema.IsSchemaFieldNetworked(attribute,name))))
                throw new InvalidOperationException($"Paintball invalid collision attribute leaf: {name}");
            return attr+offset;
        }
        return renderOnly
            ? new[]{C("m_nSolidType"),C("m_usSolidFlags"),C("m_nEnablePhysics"),
                C("m_CollisionGroup"),A("m_nCollisionGroup"),A("m_nInteractsAs"),A("m_nInteractsWith")}
            : new[]{C("m_nSolidType"),C("m_usSolidFlags"),C("m_CollisionGroup"),
                A("m_nCollisionGroup"),A("m_nInteractsWith"),C("m_vecMins"),C("m_vecMaxs")};
    }

    private static void VerifyRenderOnly(CDynamicProp prop)
    {
        var collision = prop.Collision;
        if (collision.SolidType != SolidType_t.SOLID_NONE || collision.EnablePhysics != 0 ||
            collision.CollisionGroup != 1 || collision.CollisionAttribute.CollisionGroup != 1 ||
            collision.CollisionAttribute.InteractsAs != 0 || collision.CollisionAttribute.InteractsWith != 0)
            throw new InvalidOperationException($"Paintball ball collision fields rejected: type={collision.SolidType}, flags={collision.SolidFlags}, physics={collision.EnablePhysics}, group={collision.CollisionGroup}");
    }
}


using System.Numerics;
namespace Paintball;
internal static class PaintVisualGeometry
{
    internal readonly record struct Surface(Vector3 Center,Vector3 Tangent,Vector3 Bitangent,float Pitch,float Yaw,float Roll);
    internal static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z);
    internal static bool TrySurface(Vector3 hullEnd,Vector3? exactContact,Vector3 normal,float radius,out Surface surface)
    {
        surface=default;
        if(!Finite(hullEnd)||!Finite(normal)||!float.IsFinite(radius)||radius<=0||normal.LengthSquared()<0.01f)return false;
        var n=Vector3.Normalize(normal);
        var axis=MathF.Abs(n.Z)>0.9f?Vector3.UnitX:Vector3.UnitZ;
        var tangent=Vector3.Normalize(Vector3.Cross(n,axis));
        var bitangent=Vector3.Cross(n,tangent);
        // Hull endpoint is expected to be the center of the swept AABB. The support
        // distance estimates the contact plane, then lifts the glyph slightly.
        // Trace endpoint semantics and worldtext local face orientation need CS2 validation.
        float support=radius*(MathF.Abs(n.X)+MathF.Abs(n.Y)+MathF.Abs(n.Z));
        // Prefer native exact contact when available and finite; otherwise use prior approximation.
        var center=exactContact is {} contact && Finite(contact)
            ? contact+n*0.35f
            : hullEnd-n*(support-0.35f);
        const float deg=180f/MathF.PI;
        // Paintball live observation: zero pitch/roll was horizontal; +/-90 roll
        // on a floor stood vertically. Treat the glyph normal as local +Z.
        // Rz(yaw)*Ry(pitch) maps local +Z onto the contact normal.
        float horizontal=MathF.Sqrt(n.X*n.X+n.Y*n.Y);
        float yaw=horizontal>0.00001f ? MathF.Atan2(n.Y,n.X)*deg : 0f;
        float pitch=MathF.Atan2(horizontal,n.Z)*deg;
        surface=new(center,tangent,bitangent,pitch,yaw,0f);
        return true;
    }
}

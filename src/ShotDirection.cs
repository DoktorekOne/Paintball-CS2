using System.Numerics;
namespace Paintball;
internal static class ShotDirection
{
    public static Vector3 FromAngles(float pitch,float yaw)
    {
        float p=pitch*MathF.PI/180, y=yaw*MathF.PI/180;
        return new(MathF.Cos(p)*MathF.Cos(y),MathF.Cos(p)*MathF.Sin(y),-MathF.Sin(p));
    }
}

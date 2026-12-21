namespace GHelper.Linux.Fan;

internal static class RpmControl
{
    internal static bool Valid(int rpm) => rpm is >= 2000 and <= 8700;
    internal static int Initial(int rpm,int max) => Math.Clamp(rpm*100/max,20,100);
    internal static int Next(int duty,int target,int actual)
    {
        int delta=target-actual;
        if (Math.Abs(delta)<=100) return duty;
        return Math.Clamp(duty+Math.Sign(delta)*Math.Clamp(Math.Abs(delta)/160,1,6),20,100);
    }
}

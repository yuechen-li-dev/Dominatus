namespace Dominatus.Robotics.Quadcopter3D.Tests;

// The shared sample references OpenCvSharp4.runtime.win. Linux cannot load
// OpenCvSharpExtern. Keep these tests and their assertions active on Windows.
internal static class OpenCvPlatform
{
    public const string LinuxSkipReason =
        "OpenCvSharp4.runtime.win provides no Linux native OpenCvSharpExtern library.";
}

public sealed class RequiresOpenCvFactAttribute : FactAttribute
{
    public RequiresOpenCvFactAttribute()
    {
        if (OperatingSystem.IsLinux())
            Skip = OpenCvPlatform.LinuxSkipReason;
    }
}

public sealed class RequiresOpenCvTheoryAttribute : TheoryAttribute
{
    public RequiresOpenCvTheoryAttribute()
    {
        if (OperatingSystem.IsLinux())
            Skip = OpenCvPlatform.LinuxSkipReason;
    }
}

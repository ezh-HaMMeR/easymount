using System;
using System.Threading;

internal static class MountHost
{
    private static void Main()
    {
        // Keep the new console available while EasyMount attaches to it.
        Thread.Sleep(TimeSpan.FromSeconds(15));
    }
}

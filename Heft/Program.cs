using Heft.Core;

namespace Heft;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is [ScanHelper.Arg, var pipe]) return ScanHelper.Run(pipe);
        return RunApp();
    }

    // Kept separate so the scan helper never loads the UI.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static int RunApp() { var app = new App(); app.InitializeComponent(); return app.Run(); }
}

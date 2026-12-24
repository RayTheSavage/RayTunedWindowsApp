using System.Runtime.CompilerServices;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>Where RayTuned.exe starts: the window, or the connector or the guard an AI app runs in the background, which show nothing.</summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains(AiConnector.Argument))
        {
            var v = typeof(Program).Assembly.GetName().Version!;
            return AiConnector.Run(Console.OpenStandardInput(), Console.OpenStandardOutput(), AppPaths.DataRoot, $"{v.Major}.{v.Minor}.{v.Build}", args.FirstOrDefault(a => a.StartsWith(AiChat.Argument))?[AiChat.Argument.Length..]);
        }
        if (args.Contains(AiGuard.Argument)) return AiGuard.Run(Console.OpenStandardInput(), Console.OpenStandardOutput(), AppPaths.DataRoot, args[^1]);
        return Window();
    }

    // On its own, so the other two never load the window's libraries.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Window()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}

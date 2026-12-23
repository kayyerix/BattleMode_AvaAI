using System;
using BattleMode.Services;
using Velopack;

namespace BattleMode;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        // Must run first: handles install, update and uninstall hooks.
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ =>
            {
                try { StartupService.Disable(); }
                catch (Exception ex) { Logger.Error("Could not remove auto-start.", ex); }
            })
            .Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}

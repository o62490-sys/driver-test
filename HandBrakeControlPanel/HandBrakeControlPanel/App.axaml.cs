using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using System;

#if DEBUG
using Avalonia.Diagnostics;
#endif

namespace HandBrakeControlPanel;

public partial class App : Application
{
    public override void Initialize()
    {
        string logFile = System.IO.Path.Combine(Environment.CurrentDirectory, "debug.log");
        System.IO.File.AppendAllText(logFile, "=== APP INITIALIZE STARTED ===\n");
        Console.WriteLine("=== APP INITIALIZE STARTED ===");
        AvaloniaXamlLoader.Load(this);
        System.IO.File.AppendAllText(logFile, "=== APP INITIALIZE COMPLETED ===\n");
        Console.WriteLine("=== APP INITIALIZE COMPLETED ===");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        string logFile = System.IO.Path.Combine(Environment.CurrentDirectory, "debug.log");
        System.IO.File.AppendAllText(logFile, "=== FRAMEWORK INITIALIZATION STARTED ===\n");
        Console.WriteLine("=== FRAMEWORK INITIALIZATION STARTED ===");

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            System.IO.File.AppendAllText(logFile, "=== CREATING MAIN WINDOW ===\n");
            Console.WriteLine("=== CREATING MAIN WINDOW ===");
            desktop.MainWindow = new MainWindow();
            System.IO.File.AppendAllText(logFile, "=== MAIN WINDOW CREATED ===\n");
            Console.WriteLine("=== MAIN WINDOW CREATED ===");
        }
        else
        {
            System.IO.File.AppendAllText(logFile, "=== ERROR: NOT A CLASSIC DESKTOP APPLICATION LIFETIME ===\n");
            Console.WriteLine("=== ERROR: NOT A CLASSIC DESKTOP APPLICATION LIFETIME ===");
        }

#if DEBUG
        // Enable Avalonia diagnostics in debug builds
        this.AttachDevTools();
#endif

        base.OnFrameworkInitializationCompleted();
        System.IO.File.AppendAllText(logFile, "=== FRAMEWORK INITIALIZATION COMPLETED ===\n");
        Console.WriteLine("=== FRAMEWORK INITIALIZATION COMPLETED ===");
    }
}

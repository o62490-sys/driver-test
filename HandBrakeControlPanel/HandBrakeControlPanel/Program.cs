using Avalonia;
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Linq;

namespace HandBrakeControlPanel;

class Program
{
    // P/Invoke declarations for device access
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    // Configuration structure matching the driver
    [StructLayout(LayoutKind.Sequential)]
    private struct HANDBRAKE_CONFIG
    {
        public uint Deadzone;
        public float Sensitivity;
        public bool Invert;
        public bool AxisOnlyMode;
    }
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // Check for command line arguments
        bool forceConsole = args.Contains("--console") || args.Contains("-c");
        bool forceGui = args.Contains("--gui") || args.Contains("-g");

        // Detect headless environment
        bool isHeadless = DetectHeadlessEnvironment();

        string logFile = System.IO.Path.Combine(Environment.CurrentDirectory, "debug.log");
        System.IO.File.AppendAllText(logFile, "=== PROGRAM STARTED ===\n");
        System.IO.File.AppendAllText(logFile, $"Args: {string.Join(", ", args)}\n");
        System.IO.File.AppendAllText(logFile, $"Environment: {(isHeadless ? "Headless" : "GUI-capable")}\n");
        System.IO.File.AppendAllText(logFile, $"Force console: {forceConsole}, Force GUI: {forceGui}\n");

        Console.WriteLine("🎮 HandBrake Control Panel - Starting up...");
        Console.WriteLine("==========================================");
        Console.WriteLine($"Environment: {(isHeadless ? "Headless" : "GUI-capable")}");
        Console.WriteLine($"Command line: {string.Join(" ", args)}");

        // Determine launch mode
        bool useGui = !isHeadless && !forceConsole && (forceGui || !isHeadless);

        System.IO.File.AppendAllText(logFile, $"useGui: {useGui}, isHeadless: {isHeadless}, forceConsole: {forceConsole}, forceGui: {forceGui}\n");
        Console.WriteLine($"DEBUG: useGui={useGui}, isHeadless={isHeadless}, forceConsole={forceConsole}, forceGui={forceGui}");
        Console.Out.Flush();

        if (useGui)
        {
            System.IO.File.AppendAllText(logFile, "=== ATTEMPTING GUI MODE ===\n");
            Console.WriteLine("🎨 Attempting GUI mode...");
            try
            {
                System.IO.File.AppendAllText(logFile, "=== BUILDING AVALONIA APP ===\n");
                Console.WriteLine("📋 Building Avalonia application...");
                var app = BuildAvaloniaApp();
                System.IO.File.AppendAllText(logFile, "=== STARTING WITH CLASSIC DESKTOP LIFETIME ===\n");
                Console.WriteLine("✅ Starting GUI application...");
                app.StartWithClassicDesktopLifetime(args);
                System.IO.File.AppendAllText(logFile, "=== APPLICATION EXITED NORMALLY ===\n");
                Console.WriteLine("✅ GUI application exited normally");
                return;
            }
            catch (Exception ex)
            {
                System.IO.File.AppendAllText(logFile, $"=== GUI STARTUP FAILED: {ex.Message} ===\n");
                System.IO.File.AppendAllText(logFile, $"Stack trace: {ex.StackTrace}\n");
                Console.WriteLine($"❌ GUI startup failed: {ex.Message}");
                Console.WriteLine("💡 Falling back to console mode...");
            }
        }
        else
        {
            System.IO.File.AppendAllText(logFile, "=== USING CONSOLE MODE ===\n");
            Console.WriteLine("🖥️ Using console mode...");
        }

        // Console mode - just show device connection status
        System.IO.File.AppendAllText(logFile, "=== CALLING RUN CONSOLE MODE ===\n");
        Console.WriteLine("🔧 Calling RunConsoleMode...");
        Console.Out.Flush(); // Force output
        RunConsoleMode();
        System.IO.File.AppendAllText(logFile, "=== RUN CONSOLE MODE COMPLETED ===\n");
        Console.WriteLine("✅ RunConsoleMode completed");
        Console.Out.Flush(); // Force output

        // Console test completed - exit normally
        System.IO.File.AppendAllText(logFile, "=== CONSOLE TEST COMPLETED - EXITING ===\n");
    }

    private static bool DetectHeadlessEnvironment()
    {
        try
        {
            // Check for display environment variables (Linux/Unix)
            var displayVars = new[] { "DISPLAY", "WAYLAND_DISPLAY" };
            bool hasDisplay = displayVars.Any(var => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(var)));

            // On Windows, we assume display is available unless explicitly headless
            if (OperatingSystem.IsWindows())
            {
                hasDisplay = true; // Assume Windows has display unless proven otherwise
            }

            // Check for CI/CD environment variables
            bool isCi = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")) ||
                       !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CONTINUOUS_INTEGRATION")) ||
                       !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BUILD_NUMBER"));

            // Check for explicit headless indicators
            bool explicitHeadless = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HEADLESS")) ||
                                   !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAYLESS"));

            // Check for SSH session (common headless indicator)
            bool isSsh = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSH_CLIENT")) ||
                        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSH_TTY"));

            return !hasDisplay || isCi || explicitHeadless || isSsh;
        }
        catch
        {
            // If detection fails, assume headless to be safe
            return true;
        }
    }

    private static void RunConsoleMode()
    {
        string logFile = System.IO.Path.Combine(Environment.CurrentDirectory, "debug.log");

        // Get command line arguments properly
        var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
        System.IO.File.AppendAllText(logFile, $"RunConsoleMode args: {string.Join(", ", args)}\n");

        // Force console output to be visible
        Console.WriteLine("\n🖥️ HandBrake Control Panel - Console Mode");
        Console.WriteLine("=========================================\n");
        Console.WriteLine("Available commands:");
        Console.WriteLine("  --help, -h    Show this help");
        Console.WriteLine("  --test, -t    Test device connection");
        Console.WriteLine();
        Console.Out.Flush();

        // Check for specific commands
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine("Help requested - exiting...");
            Console.Out.Flush();
            System.IO.File.AppendAllText(logFile, "=== HELP REQUESTED ===\n");
            return;
        }

        if (args.Contains("--test") || args.Contains("-t"))
        {
            Console.WriteLine("🔧 Running device connection test...");
            Console.Out.Flush();
            System.IO.File.AppendAllText(logFile, "=== TEST MODE REQUESTED ===\n");
            TestDeviceConnection();
            Console.WriteLine("✅ Test completed");
            Console.Out.Flush();
            return;
        }

        // Default: run device connection test automatically
        Console.WriteLine("🔧 Running automatic device connection test...");
        Console.Out.Flush();
        System.IO.File.AppendAllText(logFile, "=== RUNNING AUTOMATIC DEVICE TEST ===\n");
        TestDeviceConnection();
        Console.WriteLine("✅ Automatic test completed");
        Console.Out.Flush();
    }

    private static void TestDeviceConnection()
    {
        string logFile = System.IO.Path.Combine(Environment.CurrentDirectory, "debug.log");

        string output = "\n🔍 Testing HandBrake Device Connection\n";
        output += "=====================================\n\n";
        output += "🎮 Attempting to connect to handbrake device...\n";

        System.IO.File.AppendAllText(logFile, output);
        Console.WriteLine(output);
        Console.Out.Flush();

        try
        {
            // Try the control device first (created by the driver)
            string controlDevicePath = @"\\.\analogHandbrake";
            output = $"Trying control device: {controlDevicePath}\n";
            System.IO.File.AppendAllText(logFile, output);
            Console.WriteLine(output);
            Console.Out.Flush();

            var deviceHandle = CreateFile(
                controlDevicePath,
                0x80000000 | 0x40000000, // GENERIC_READ | GENERIC_WRITE
                0x00000001 | 0x00000002, // FILE_SHARE_READ | FILE_SHARE_WRITE
                IntPtr.Zero,
                3, // OPEN_EXISTING
                0,
                IntPtr.Zero);

            if (!deviceHandle.IsInvalid)
            {
                output = $"✅ Successfully connected to control device: {controlDevicePath}\n\n";
                output += "🔧 Testing configuration read...\n";
                System.IO.File.AppendAllText(logFile, output);
                Console.WriteLine(output);
                Console.Out.Flush();

                // Test the connection by trying to get config
                TestConfigRead(deviceHandle);

                deviceHandle.Close();
                return;
            }
            else
            {
                int errorCode = Marshal.GetLastWin32Error();
                output = $"❌ Control device not available (Error: 0x{errorCode:X8})\n";
                System.IO.File.AppendAllText(logFile, output);
                Console.WriteLine(output);
                Console.Out.Flush();
            }

            // Fallback: Try direct HID device paths if control device fails
            string[] fallbackPaths = new[]
            {
                @"\\.\HID#VID_1A86&PID_6D3A#6&1b037150&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}",
                @"\\.\HID#VID_1A86&PID_6D3A#6&1efc93c3&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}",
                @"\\.\HID#VID_1A86&PID_6D3A#6&1B037150&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}",
                @"\\.\HID#VID_1A86&PID_6D3A#6&1EFC93C3&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}"
            };

            foreach (string devicePath in fallbackPaths)
            {
                output = $"Trying fallback HID device: {devicePath}\n";
                System.IO.File.AppendAllText(logFile, output);
                Console.WriteLine(output);
                Console.Out.Flush();

                deviceHandle = CreateFile(
                    devicePath,
                    0x80000000 | 0x40000000, // GENERIC_READ | GENERIC_WRITE
                    0x00000001 | 0x00000002, // FILE_SHARE_READ | FILE_SHARE_WRITE
                    IntPtr.Zero,
                    3, // OPEN_EXISTING
                    0,
                    IntPtr.Zero);

                if (!deviceHandle.IsInvalid)
                {
                    output = $"✅ Successfully connected to HID device: {devicePath}\n\n";
                    output += "🔧 Testing configuration read...\n";
                    System.IO.File.AppendAllText(logFile, output);
                    Console.WriteLine(output);
                    Console.Out.Flush();

                    // Test the connection
                    TestConfigRead(deviceHandle);

                    deviceHandle.Close();
                    return;
                }
                else
                {
                    int errorCode = Marshal.GetLastWin32Error();
                    output = $"❌ Failed to open {devicePath}, Error: 0x{errorCode:X8}\n";
                    System.IO.File.AppendAllText(logFile, output);
                    Console.WriteLine(output);
                    Console.Out.Flush();
                }
            }

            output = "❌ All connection attempts failed\n";
            output += "💡 Make sure:\n";
            output += "   1. The analog handbrake is plugged in\n";
            output += "   2. The USB driver is installed and running\n";
            output += "   3. Check Device Manager for 'analogHandbrake' device\n\n";
            System.IO.File.AppendAllText(logFile, output);
            Console.WriteLine(output);
            Console.Out.Flush();

        }
        catch (Exception ex)
        {
            output = $"❌ Error during device connection test: {ex.Message}\n";
            System.IO.File.AppendAllText(logFile, output);
            Console.WriteLine(output);
            Console.Out.Flush();
        }
    }

    private static void TestConfigRead(SafeFileHandle deviceHandle)
    {
        try
        {
            // Try to get configuration to test the connection
            HANDBRAKE_CONFIG testConfig = new HANDBRAKE_CONFIG();
            IntPtr configPtr = Marshal.AllocHGlobal(Marshal.SizeOf(testConfig));

            try
            {
                Marshal.StructureToPtr(testConfig, configPtr, false);

                uint bytesReturned;
                bool success = DeviceIoControl(
                    deviceHandle,
                    0x00222000, // IOCTL_HANDBRAKE_GET_CONFIG
                    IntPtr.Zero,
                    0,
                    configPtr,
                    (uint)Marshal.SizeOf(testConfig),
                    out bytesReturned,
                    IntPtr.Zero);

                if (success)
                {
                    testConfig = Marshal.PtrToStructure<HANDBRAKE_CONFIG>(configPtr);
                    Console.WriteLine($"✅ Configuration read successful!");
                    Console.WriteLine($"   Deadzone: {testConfig.Deadzone}");
                    Console.WriteLine($"   Sensitivity: {testConfig.Sensitivity:F1}");
                    Console.WriteLine($"   Invert: {testConfig.Invert}");
                    Console.WriteLine($"   Axis Only Mode: {testConfig.AxisOnlyMode}");
                }
                else
                {
                    int errorCode = Marshal.GetLastWin32Error();
                    Console.WriteLine($"❌ Configuration read failed (Error: 0x{errorCode:X8})");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(configPtr);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"❌ Error during config test: {ex.Message}");
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}

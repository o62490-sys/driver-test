using System;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Collections.Generic;
using Avalonia.Media;

using Avalonia.Interactivity;
using Avalonia.Threading;
using System.Diagnostics;

namespace HandBrakeControlPanel;

/// <summary>
/// Simple debug logging utility
/// </summary>
public class DebugLogger
{
    private readonly List<string> logs = new();
    private readonly TextBox debugTextBox;

    public DebugLogger(TextBox textBox)
    {
        debugTextBox = textBox;
    }

    public void Log(string message)
    {
        string timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
        string logEntry = $"[{timestamp}] {message}";
        logs.Add(logEntry);

        // Keep only last 1000 entries
        if (logs.Count > 1000)
            logs.RemoveAt(0);

        // Update UI on UI thread
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            debugTextBox.Text = string.Join(Environment.NewLine, logs);
            // Scroll to end by setting caret position
            debugTextBox.CaretIndex = debugTextBox.Text.Length;
        });
    }

    public void Clear()
    {
        logs.Clear();
        Dispatcher.UIThread.InvokeAsync(() => debugTextBox.Text = "");
    }

    public List<string> GetLogs() => new(logs);
}

// HID device structures removed - using hardcoded paths

/// <summary>
/// Configuration structure matching the driver (VirtualDeviceMode temporarily ignored)
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct HANDBRAKE_CONFIG
{
    public uint Deadzone;
    public float Sensitivity;
    public bool Invert;
    public bool AxisOnlyMode;
    // public bool VirtualDeviceMode; // Temporarily commented out to match driver
}

public partial class MainWindow : Window
{

    // IOCTL constants matching the driver
    private const uint IOCTL_HANDBRAKE_GET_CONFIG = 0x00222000;
    private const uint IOCTL_HANDBRAKE_SET_CONFIG = 0x00222004;
    private const uint IOCTL_HANDBRAKE_READ_VALUE = 0x00222008;

    // P/Invoke declarations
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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        IntPtr lpOverlapped);

    // SetupAPI for HID enumeration
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, IntPtr Enumerator, IntPtr hwndParent, uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr DeviceInfoSet, IntPtr DeviceInfoData, ref Guid InterfaceClassGuid, uint MemberIndex, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr DeviceInfoSet, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData, IntPtr DeviceInterfaceDetailData, uint DeviceInterfaceDetailDataSize, out uint RequiredSize, IntPtr DeviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct SP_DEVICE_INTERFACE_DETAIL_DATA
    {
        public uint cbSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string DevicePath;
    }

    private static Guid GUID_DEVINTERFACE_HID = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");

    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    private SafeFileHandle? deviceHandle;
    private string profilesDir;
    private bool isMonitoring = false;
    private Task? monitoringTask;
    private DebugLogger? debugLogger;
    private bool deviceConnected = false;

    public IBrush ConnectionStatusColor =>
        deviceConnected ? Brushes.Green : Brushes.Red;

    private void ShowMessageBox(string message, string title)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 400,
            Height = 150,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    new Button
                    {
                        Content = "OK",
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                        Margin = new Thickness(0, 20, 0, 0)
                    }
                }
            }
        };

        var okButton = (Button)((StackPanel)dialog.Content).Children[1];
        okButton.Click += (_, _) => dialog.Close();

        dialog.ShowDialog(this);
    }

    public MainWindow()
    {
        string logFile = System.IO.Path.Combine(Environment.CurrentDirectory, "debug.log");
        System.IO.File.AppendAllText(logFile, "=== MainWindow constructor called ===\n");
        Console.WriteLine("=== MainWindow constructor called ===");

        System.IO.File.AppendAllText(logFile, "=== LOADING XAML ===\n");
        Console.WriteLine("=== LOADING XAML ===");
        AvaloniaXamlLoader.Load(this);
        System.IO.File.AppendAllText(logFile, "=== XAML loaded ===\n");
        Console.WriteLine("=== XAML loaded ===");

        // Note: In Avalonia, controls are not available immediately after XAML loading
        // Debug logger and event binding will be done in the Opened event

        // Setup profiles
        profilesDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HandBrakeControlPanel", "profiles");
        Directory.CreateDirectory(profilesDir);
        if (debugLogger != null)
            debugLogger.Log($"Profiles directory: {profilesDir}");
        LoadProfiles();

        // Defer device connection until after UI is fully rendered
        this.Closed += MainWindow_Closed;

        // Use Dispatcher to defer initialization until UI is ready
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            // Small delay to ensure UI is fully rendered
            await Task.Delay(100);
            InitializeWindow();
        });

        System.IO.File.AppendAllText(logFile, "=== EVENT HANDLERS REGISTERED ===\n");
        System.IO.File.AppendAllText(logFile, "=== MainWindow constructor completed ===\n");
        Console.WriteLine("=== EVENT HANDLERS REGISTERED ===");
        Console.WriteLine("=== MainWindow constructor completed ===");
    }

    protected override void OnOpened(EventArgs e)
    {
        string logFile = System.IO.Path.Combine(Environment.CurrentDirectory, "debug.log");
        System.IO.File.AppendAllText(logFile, "=== ONOPENED OVERRIDE CALLED ===\n");
        Console.WriteLine("=== ONOPENED OVERRIDE CALLED ===");

        base.OnOpened(e);

        // Call our initialization logic
        InitializeWindow();
    }

    private void MainWindow_Loaded(object? sender, RoutedEventArgs e)
    {
        string logFile = System.IO.Path.Combine(Environment.CurrentDirectory, "debug.log");
        System.IO.File.AppendAllText(logFile, "=== LOADED EVENT CALLED ===\n");
        Console.WriteLine("=== LOADED EVENT CALLED ===");

        // Call our initialization logic
        InitializeWindow();
    }

    private void MainWindow_AttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        string logFile = System.IO.Path.Combine(Environment.CurrentDirectory, "debug.log");
        System.IO.File.AppendAllText(logFile, "=== ATTACHED TO VISUAL TREE EVENT CALLED ===\n");
        Console.WriteLine("=== ATTACHED TO VISUAL TREE EVENT CALLED ===");

        // Call our initialization logic
        InitializeWindow();
    }

    private void InitializeWindow()
    {
        string logFile = System.IO.Path.Combine(Environment.CurrentDirectory, "debug.log");
        System.IO.File.AppendAllText(logFile, "=== INITIALIZE WINDOW STARTED ===\n");
        Console.WriteLine("=== INITIALIZE WINDOW STARTED ===");

        try
        {
            System.IO.File.AppendAllText(logFile, "=== CHECKING CONTROLS AVAILABILITY ===\n");
            Console.WriteLine("=== CHECKING CONTROLS AVAILABILITY ===");

            // Check if controls are available
            System.IO.File.AppendAllText(logFile, $"DebugLogTextBox: {DebugLogTextBox != null}\n");
            System.IO.File.AppendAllText(logFile, $"DeadzoneSlider: {DeadzoneSlider != null}\n");
            System.IO.File.AppendAllText(logFile, $"SensitivitySlider: {SensitivitySlider != null}\n");
            System.IO.File.AppendAllText(logFile, $"ConnectionStatusText: {ConnectionStatusText != null}\n");

            Console.WriteLine($"DebugLogTextBox: {DebugLogTextBox != null}");
            Console.WriteLine($"DeadzoneSlider: {DeadzoneSlider != null}");
            Console.WriteLine($"SensitivitySlider: {SensitivitySlider != null}");
            Console.WriteLine($"ConnectionStatusText: {ConnectionStatusText != null}");

            // Initialize debug logger and bind events now that controls are available
            System.IO.File.AppendAllText(logFile, "=== INITIALIZING DEBUG LOGGER ===\n");
            Console.WriteLine("=== INITIALIZING DEBUG LOGGER ===");
            if (DebugLogTextBox != null && debugLogger == null)
            {
                debugLogger = new DebugLogger(DebugLogTextBox);
                debugLogger.Log("HandBrake Control Panel started");
                System.IO.File.AppendAllText(logFile, "=== DEBUG LOGGER INITIALIZED SUCCESSFULLY ===\n");
                Console.WriteLine("=== DEBUG LOGGER INITIALIZED SUCCESSFULLY ===");
            }
            else
            {
                System.IO.File.AppendAllText(logFile, "=== DEBUG LOGGER INITIALIZATION FAILED ===\n");
                Console.WriteLine("=== DEBUG LOGGER INITIALIZATION FAILED ===");
            }

            // Bind slider value changes
            System.IO.File.AppendAllText(logFile, "=== BINDING SLIDER EVENTS ===\n");
            Console.WriteLine("=== BINDING SLIDER EVENTS ===");
            if (DeadzoneSlider != null)
            {
                DeadzoneSlider.ValueChanged += DeadzoneSlider_ValueChanged;
                debugLogger?.Log("DeadzoneSlider event bound");
                System.IO.File.AppendAllText(logFile, "DeadzoneSlider event bound\n");
                Console.WriteLine("DeadzoneSlider event bound");
            }
            else
            {
                System.IO.File.AppendAllText(logFile, "DeadzoneSlider is null - cannot bind event\n");
                Console.WriteLine("DeadzoneSlider is null - cannot bind event");
            }

            if (SensitivitySlider != null)
            {
                SensitivitySlider.ValueChanged += SensitivitySlider_ValueChanged;
                debugLogger?.Log("SensitivitySlider event bound");
                System.IO.File.AppendAllText(logFile, "SensitivitySlider event bound\n");
                Console.WriteLine("SensitivitySlider event bound");
            }
            else
            {
                System.IO.File.AppendAllText(logFile, "SensitivitySlider is null - cannot bind event\n");
                Console.WriteLine("SensitivitySlider is null - cannot bind event");
            }

            System.IO.File.AppendAllText(logFile, "=== CALLING OPEN DEVICE ===\n");
            Console.WriteLine("=== CALLING OPEN DEVICE ===");
            // Open device handle and load configuration after window is fully loaded
            OpenDevice();
            System.IO.File.AppendAllText(logFile, "=== OPEN DEVICE COMPLETED ===\n");
            Console.WriteLine("=== OPEN DEVICE COMPLETED ===");

            System.IO.File.AppendAllText(logFile, "=== CALLING REFRESH CONFIGURATION ===\n");
            Console.WriteLine("=== CALLING REFRESH CONFIGURATION ===");
            RefreshConfiguration();
            System.IO.File.AppendAllText(logFile, "=== REFRESH CONFIGURATION COMPLETED ===\n");
            Console.WriteLine("=== REFRESH CONFIGURATION COMPLETED ===");

            // Start virtual device if it was enabled in the last configuration
            if (VirtualDeviceModeCheckBox?.IsChecked == true)
            {
                System.IO.File.AppendAllText(logFile, "=== STARTING VIRTUAL DEVICE ===\n");
                Console.WriteLine("=== STARTING VIRTUAL DEVICE ===");
                StartVirtualDevice();
                System.IO.File.AppendAllText(logFile, "=== VIRTUAL DEVICE STARTED ===\n");
                Console.WriteLine("=== VIRTUAL DEVICE STARTED ===");
            }
            else
            {
                System.IO.File.AppendAllText(logFile, "=== VIRTUAL DEVICE NOT ENABLED ===\n");
                Console.WriteLine("=== VIRTUAL DEVICE NOT ENABLED ===");
            }

            System.IO.File.AppendAllText(logFile, "=== INITIALIZE WINDOW COMPLETED SUCCESSFULLY ===\n");
            Console.WriteLine("=== INITIALIZE WINDOW COMPLETED SUCCESSFULLY ===");
        }
        catch (Exception ex)
        {
            System.IO.File.AppendAllText(logFile, $"=== CRITICAL ERROR IN INITIALIZE WINDOW: {ex.Message} ===\n");
            System.IO.File.AppendAllText(logFile, $"=== STACK TRACE: {ex.StackTrace} ===\n");
            Console.WriteLine($"=== CRITICAL ERROR IN INITIALIZE WINDOW: {ex.Message} ===");
            Console.WriteLine($"=== STACK TRACE: {ex.StackTrace} ===");
            debugLogger?.Log($"Critical error during initialization: {ex.Message}");
            // Close the app gracefully on critical errors
            this.Close();
        }
    }

    private void MainWindow_Opened(object? sender, EventArgs e)
    {
        Console.WriteLine("=== MAIN WINDOW OPENED EVENT STARTED ===");
        string logFile = System.IO.Path.Combine(Environment.CurrentDirectory, "debug.log");
        System.IO.File.AppendAllText(logFile, "=== MAIN WINDOW OPENED EVENT STARTED ===\n");

        try
        {
            System.IO.File.AppendAllText(logFile, "=== CHECKING CONTROLS AVAILABILITY ===\n");
            Console.WriteLine("=== CHECKING CONTROLS AVAILABILITY ===");

            // Check if controls are available
            System.IO.File.AppendAllText(logFile, $"DebugLogTextBox: {DebugLogTextBox != null}\n");
            System.IO.File.AppendAllText(logFile, $"DeadzoneSlider: {DeadzoneSlider != null}\n");
            System.IO.File.AppendAllText(logFile, $"SensitivitySlider: {SensitivitySlider != null}\n");
            System.IO.File.AppendAllText(logFile, $"ConnectionStatusText: {ConnectionStatusText != null}\n");

            Console.WriteLine($"DebugLogTextBox: {DebugLogTextBox != null}");
            Console.WriteLine($"DeadzoneSlider: {DeadzoneSlider != null}");
            Console.WriteLine($"SensitivitySlider: {SensitivitySlider != null}");
            Console.WriteLine($"ConnectionStatusText: {ConnectionStatusText != null}");

            // Initialize debug logger and bind events now that controls are available
            System.IO.File.AppendAllText(logFile, "=== INITIALIZING DEBUG LOGGER ===\n");
            Console.WriteLine("=== INITIALIZING DEBUG LOGGER ===");
            if (DebugLogTextBox != null && debugLogger == null)
            {
                debugLogger = new DebugLogger(DebugLogTextBox);
                debugLogger.Log("HandBrake Control Panel started");
                System.IO.File.AppendAllText(logFile, "=== DEBUG LOGGER INITIALIZED SUCCESSFULLY ===\n");
                Console.WriteLine("=== DEBUG LOGGER INITIALIZED SUCCESSFULLY ===");
            }
            else
            {
                System.IO.File.AppendAllText(logFile, "=== DEBUG LOGGER INITIALIZATION FAILED ===\n");
                Console.WriteLine("=== DEBUG LOGGER INITIALIZATION FAILED ===");
            }

            // Bind slider value changes
            System.IO.File.AppendAllText(logFile, "=== BINDING SLIDER EVENTS ===\n");
            Console.WriteLine("=== BINDING SLIDER EVENTS ===");
            if (DeadzoneSlider != null)
            {
                DeadzoneSlider.ValueChanged += DeadzoneSlider_ValueChanged;
                debugLogger?.Log("DeadzoneSlider event bound");
                System.IO.File.AppendAllText(logFile, "DeadzoneSlider event bound\n");
                Console.WriteLine("DeadzoneSlider event bound");
            }
            else
            {
                System.IO.File.AppendAllText(logFile, "DeadzoneSlider is null - cannot bind event\n");
                Console.WriteLine("DeadzoneSlider is null - cannot bind event");
            }

            if (SensitivitySlider != null)
            {
                SensitivitySlider.ValueChanged += SensitivitySlider_ValueChanged;
                debugLogger?.Log("SensitivitySlider event bound");
                System.IO.File.AppendAllText(logFile, "SensitivitySlider event bound\n");
                Console.WriteLine("SensitivitySlider event bound");
            }
            else
            {
                System.IO.File.AppendAllText(logFile, "SensitivitySlider is null - cannot bind event\n");
                Console.WriteLine("SensitivitySlider is null - cannot bind event");
            }

            System.IO.File.AppendAllText(logFile, "=== CALLING OPEN DEVICE ===\n");
            Console.WriteLine("=== CALLING OPEN DEVICE ===");
            // Open device handle and load configuration after window is fully loaded
            OpenDevice();
            System.IO.File.AppendAllText(logFile, "=== OPEN DEVICE COMPLETED ===\n");
            Console.WriteLine("=== OPEN DEVICE COMPLETED ===");

            System.IO.File.AppendAllText(logFile, "=== CALLING REFRESH CONFIGURATION ===\n");
            Console.WriteLine("=== CALLING REFRESH CONFIGURATION ===");
            RefreshConfiguration();
            System.IO.File.AppendAllText(logFile, "=== REFRESH CONFIGURATION COMPLETED ===\n");
            Console.WriteLine("=== REFRESH CONFIGURATION COMPLETED ===");

            // Start virtual device if it was enabled in the last configuration
            if (VirtualDeviceModeCheckBox?.IsChecked == true)
            {
                System.IO.File.AppendAllText(logFile, "=== STARTING VIRTUAL DEVICE ===\n");
                Console.WriteLine("=== STARTING VIRTUAL DEVICE ===");
                StartVirtualDevice();
                System.IO.File.AppendAllText(logFile, "=== VIRTUAL DEVICE STARTED ===\n");
                Console.WriteLine("=== VIRTUAL DEVICE STARTED ===");
            }
            else
            {
                System.IO.File.AppendAllText(logFile, "=== VIRTUAL DEVICE NOT ENABLED ===\n");
                Console.WriteLine("=== VIRTUAL DEVICE NOT ENABLED ===");
            }

            System.IO.File.AppendAllText(logFile, "=== MAIN WINDOW OPENED EVENT COMPLETED SUCCESSFULLY ===\n");
            Console.WriteLine("=== MAIN WINDOW OPENED EVENT COMPLETED SUCCESSFULLY ===");
        }
        catch (Exception ex)
        {
            System.IO.File.AppendAllText(logFile, $"=== CRITICAL ERROR IN MAIN WINDOW OPENED: {ex.Message} ===\n");
            System.IO.File.AppendAllText(logFile, $"=== STACK TRACE: {ex.StackTrace} ===\n");
            Console.WriteLine($"=== CRITICAL ERROR IN MAIN WINDOW OPENED: {ex.Message} ===");
            Console.WriteLine($"=== STACK TRACE: {ex.StackTrace} ===");
            debugLogger?.Log($"Critical error during initialization: {ex.Message}");
            // Close the app gracefully on critical errors
            this.Close();
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        try
        {
            // Clean up resources
            isMonitoring = false;
            monitoringTask?.Wait(1000); // Wait up to 1 second for monitoring to stop

            // Stop virtual device if active
            StopVirtualDevice();

            if (deviceHandle != null && !deviceHandle.IsInvalid)
            {
                deviceHandle.Close();
                deviceHandle = null;
                debugLogger?.Log("Device handle closed");
            }

            // Virtual device resources are managed by the worker task

            debugLogger?.Log("Application closed gracefully");
        }
        catch (Exception ex)
        {
            // Log but don't crash during cleanup
            Console.WriteLine($"Error during cleanup: {ex.Message}");
        }
    }

    private void UpdateConnectionStatus()
    {
        if (ConnectionStatusText != null)
        {
            string statusText = deviceConnected ? "✓ Device Connected" : "✗ Device Not Found";
            ConnectionStatusText.Text = statusText;

            // Update the border color
            if (ConnectionStatusText.Parent is Border border)
            {
                border.Background = deviceConnected ? Brushes.Green : Brushes.Red;
            }
        }
    }

    private bool IsRunningAsAdministrator()
    {
        try
        {
            var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private void EnumerateHidDevices()
    {
        try
        {
            debugLogger?.Log("Starting HID device enumeration...");

            IntPtr deviceInfoSet = SetupDiGetClassDevs(ref GUID_DEVINTERFACE_HID, IntPtr.Zero, IntPtr.Zero, 0x12); // DIGCF_PRESENT | DIGCF_DEVICEINTERFACE

            if (deviceInfoSet == IntPtr.Zero)
            {
                debugLogger?.Log("Failed to get device info set for HID devices");
                return;
            }

            SP_DEVICE_INTERFACE_DATA deviceInterfaceData = new SP_DEVICE_INTERFACE_DATA();
            deviceInterfaceData.cbSize = (uint)Marshal.SizeOf(deviceInterfaceData);

            uint deviceIndex = 0;
            int deviceCount = 0;

            while (SetupDiEnumDeviceInterfaces(deviceInfoSet, IntPtr.Zero, ref GUID_DEVINTERFACE_HID, deviceIndex, ref deviceInterfaceData))
            {
                // Get the required buffer size
                uint requiredSize = 0;
                bool sizeResult = SetupDiGetDeviceInterfaceDetail(deviceInfoSet, ref deviceInterfaceData, IntPtr.Zero, 0, out requiredSize, IntPtr.Zero);

                if (requiredSize > 0 && requiredSize < 1024) // Sanity check - path shouldn't be > 1KB
                {
                    IntPtr detailDataBuffer = Marshal.AllocHGlobal((int)requiredSize);
                    if (detailDataBuffer != IntPtr.Zero)
                    {
                        try
                        {
                            // Initialize the structure with the correct size
                            SP_DEVICE_INTERFACE_DETAIL_DATA detailData = new SP_DEVICE_INTERFACE_DETAIL_DATA();
                            detailData.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DETAIL_DATA));

                            Marshal.StructureToPtr(detailData, detailDataBuffer, false);

                            if (SetupDiGetDeviceInterfaceDetail(deviceInfoSet, ref deviceInterfaceData, detailDataBuffer, requiredSize, out requiredSize, IntPtr.Zero))
                            {
                                detailData = Marshal.PtrToStructure<SP_DEVICE_INTERFACE_DETAIL_DATA>(detailDataBuffer);
                                deviceCount++;

                                // Safe string handling
                                string devicePath = detailData.DevicePath ?? "";
                                debugLogger?.Log($"HID Device {deviceCount}: {devicePath}");

                                // Check if this looks like our handbrake device
                                if (!string.IsNullOrEmpty(devicePath) &&
                                    devicePath.Contains("VID_1A86") &&
                                    devicePath.Contains("PID_6D3A"))
                                {
                                    debugLogger?.Log($"  ^^^ This appears to be the analog handbrake device!");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            debugLogger?.Log($"Error processing device {deviceIndex}: {ex.Message}");
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(detailDataBuffer);
                        }
                    }
                    else
                    {
                        debugLogger?.Log($"Failed to allocate memory for device {deviceIndex}");
                    }
                }
                else if (requiredSize >= 1024)
                {
                    debugLogger?.Log($"Skipping device {deviceIndex} - path too long ({requiredSize} bytes)");
                }

                deviceIndex++;

                // Prevent infinite loops
                if (deviceIndex > 100)
                {
                    debugLogger?.Log("Too many devices, stopping enumeration");
                    break;
                }
            }

            SetupDiDestroyDeviceInfoList(deviceInfoSet);
            debugLogger?.Log($"Found {deviceCount} HID devices total");
        }
        catch (Exception ex)
        {
            debugLogger?.Log($"Error enumerating HID devices: {ex.Message}");
        }
    }

    private void TestDeviceConnection()
    {
        debugLogger?.Log("Testing device connection...");

        if (deviceHandle == null || deviceHandle.IsInvalid)
        {
            debugLogger?.Log("✗ Cannot test connection: device handle is null or invalid");
            return;
        }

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
                    IOCTL_HANDBRAKE_GET_CONFIG,
                    IntPtr.Zero,
                    0,
                    configPtr,
                    (uint)Marshal.SizeOf(testConfig),
                    out bytesReturned,
                    IntPtr.Zero);

                if (success)
                {
                    testConfig = Marshal.PtrToStructure<HANDBRAKE_CONFIG>(configPtr);
                    debugLogger?.Log($"✓ Connection test successful - got config: Deadzone={testConfig.Deadzone}, Sensitivity={testConfig.Sensitivity:F1}, Invert={testConfig.Invert}, AxisOnly={testConfig.AxisOnlyMode}");
                }
                else
                {
                    int errorCode = Marshal.GetLastWin32Error();
                    debugLogger?.Log($"✗ Connection test failed - DeviceIoControl error: 0x{errorCode:X8}");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(configPtr);
            }
        }
        catch (Exception ex)
        {
            debugLogger?.Log($"✗ Connection test failed with exception: {ex.Message}");
        }
    }

    private string GetWin32ErrorMessage(int errorCode)
    {
        try
        {
            return new System.ComponentModel.Win32Exception(errorCode).Message;
        }
        catch
        {
            return $"Unknown error (0x{errorCode:X8})";
        }
    }

    private void OpenDevice()
    {
        debugLogger?.Log("Attempting to connect to handbrake device...");

        // Check if we already have a handle
        if (deviceHandle != null && !deviceHandle.IsInvalid)
        {
            debugLogger?.Log("Already have a valid device handle, closing it first");
            try
            {
                deviceHandle.Close();
                deviceHandle = null;
            }
            catch (Exception ex)
            {
                debugLogger?.Log($"Error closing existing handle: {ex.Message}");
            }
        }

        // Try the control device first (created by the driver)
        string controlDevicePath = @"\\.\analogHandbrake";
        debugLogger?.Log($"Trying control device: {controlDevicePath}");

        deviceHandle = CreateFile(
            controlDevicePath,
            GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (!deviceHandle.IsInvalid)
        {
            deviceConnected = true;
            UpdateConnectionStatus();
            debugLogger?.Log($"✓ Successfully connected to control device: {controlDevicePath}");
            return;
        }
        else
        {
            int errorCode = Marshal.GetLastWin32Error();
            debugLogger?.Log($"Control device not available (Error: 0x{errorCode:X8}), trying HID devices...");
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
            debugLogger?.Log($"Trying fallback HID device: {devicePath}");
            deviceHandle = CreateFile(
                devicePath,
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (!deviceHandle.IsInvalid)
            {
                deviceConnected = true;
                UpdateConnectionStatus();
                debugLogger?.Log($"✓ Successfully connected to HID device: {devicePath}");
                return;
            }
            else
            {
                int errorCode = Marshal.GetLastWin32Error();
                debugLogger?.Log($"Failed to open {devicePath}, Error: 0x{errorCode:X8}");
            }
        }

        deviceConnected = false;
        UpdateConnectionStatus();
        debugLogger?.Log("✗ All connection attempts failed - make sure handbrake is plugged in and driver is installed");
    }

    private void RefreshConfiguration()
    {
        if (deviceHandle == null || deviceHandle.IsInvalid)
            return;

        HANDBRAKE_CONFIG config = new HANDBRAKE_CONFIG();
        IntPtr configPtr = Marshal.AllocHGlobal(Marshal.SizeOf(config));

        try
        {
            Marshal.StructureToPtr(config, configPtr, false);

            uint bytesReturned;
            bool success = DeviceIoControl(
                deviceHandle,
                IOCTL_HANDBRAKE_GET_CONFIG,
                IntPtr.Zero,
                0,
                configPtr,
                (uint)Marshal.SizeOf(config),
                out bytesReturned,
                IntPtr.Zero);

            if (success)
            {
                config = Marshal.PtrToStructure<HANDBRAKE_CONFIG>(configPtr);

                // Update UI
                if (DeadzoneSlider != null) DeadzoneSlider.Value = config.Deadzone;
                if (SensitivitySlider != null) SensitivitySlider.Value = config.Sensitivity;
                if (InvertCheckBox != null) InvertCheckBox.IsChecked = config.Invert;
                if (AxisOnlyModeCheckBox != null) AxisOnlyModeCheckBox.IsChecked = config.AxisOnlyMode;
                // if (VirtualDeviceModeCheckBox != null) VirtualDeviceModeCheckBox.IsChecked = config.VirtualDeviceMode; // Temporarily ignored
            }
            else
            {
                ShowMessageBox("Failed to read configuration from device.", "Error");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(configPtr);
        }
    }

    private void ApplyConfiguration()
    {
        if (deviceHandle == null || deviceHandle.IsInvalid)
        {
            debugLogger?.Log("✗ Cannot apply config: device not connected");
            ShowMessageBox("Device not connected.", "Error");
            return;
        }

        HANDBRAKE_CONFIG config = new HANDBRAKE_CONFIG
        {
            Deadzone = DeadzoneSlider != null ? (uint)DeadzoneSlider.Value : 0,
            Sensitivity = SensitivitySlider != null ? (float)SensitivitySlider.Value : 1.0f,
            Invert = InvertCheckBox?.IsChecked ?? false,
            AxisOnlyMode = AxisOnlyModeCheckBox?.IsChecked ?? false
            // VirtualDeviceMode = VirtualDeviceModeCheckBox?.IsChecked ?? false // Temporarily ignored
        };

        debugLogger?.Log($"Applying config: Deadzone={config.Deadzone}, Sensitivity={config.Sensitivity:F1}, Invert={config.Invert}, AxisOnly={config.AxisOnlyMode}");

        IntPtr configPtr = Marshal.AllocHGlobal(Marshal.SizeOf(config));

        try
        {
            Marshal.StructureToPtr(config, configPtr, false);

            uint bytesReturned;
            bool success = DeviceIoControl(
                deviceHandle,
                IOCTL_HANDBRAKE_SET_CONFIG,
                configPtr,
                (uint)Marshal.SizeOf(config),
                IntPtr.Zero,
                0,
                out bytesReturned,
                IntPtr.Zero);

            if (success)
            {
                debugLogger?.Log("✓ Configuration applied successfully");

                // Virtual device mode temporarily disabled
                // TODO: Re-enable when virtual device support is added back
                // if (VirtualDeviceModeCheckBox?.IsChecked == true)
                // {
                //     StartVirtualDevice();
                // }
                // else
                // {
                //     StopVirtualDevice();
                // }

                ShowMessageBox("Settings applied successfully!", "Success");
            }
            else
            {
                int errorCode = Marshal.GetLastWin32Error();
                debugLogger?.Log($"✗ Failed to apply config. Error: 0x{errorCode:X8}");
                ShowMessageBox($"Failed to apply settings (Error: 0x{errorCode:X8})", "Error");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(configPtr);
        }
    }

    private uint ReadLiveValue()
    {
        if (deviceHandle == null || deviceHandle.IsInvalid)
            return 0;

        IntPtr bufferPtr = Marshal.AllocHGlobal(2);
        try
        {
            uint bytesReturned;
            bool success = DeviceIoControl(
                deviceHandle,
                IOCTL_HANDBRAKE_READ_VALUE,
                IntPtr.Zero,
                0,
                bufferPtr,
                2,
                out bytesReturned,
                IntPtr.Zero);

            if (success && bytesReturned == 2)
            {
                byte[] buffer = new byte[2];
                Marshal.Copy(bufferPtr, buffer, 0, 2);
                return (uint)(buffer[0] | (buffer[1] << 8));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(bufferPtr);
        }

        return 0;
    }

    private void TestValue()
    {
        if (InputTextBox == null || OutputTextBox == null || DeadzoneSlider == null || SensitivitySlider == null || InvertCheckBox == null)
        {
            debugLogger?.Log("✗ Test controls not initialized");
            ShowMessageBox("Test controls not initialized.", "Error");
            return;
        }

        debugLogger?.Log($"Testing value calculation with input: {InputTextBox.Text}");

        if (!uint.TryParse(InputTextBox.Text, out uint inputValue))
        {
            debugLogger?.Log("✗ Invalid input value - must be number 0-1023");
            ShowMessageBox("Invalid input value. Please enter a number between 0 and 1023.", "Error");
            return;
        }

        if (inputValue > 1023)
        {
            inputValue = 1023;
            debugLogger?.Log("Input clamped to 1023 (max)");
        }

        uint center = 512;
        uint deadzone = (uint)DeadzoneSlider.Value;

        debugLogger?.Log($"Center: {center}, Deadzone: {deadzone}, Sensitivity: {SensitivitySlider.Value:F1}, Invert: {InvertCheckBox.IsChecked}");

        bool inDeadzone = inputValue >= center - deadzone && inputValue <= center + deadzone;
        if (inDeadzone)
        {
            debugLogger?.Log($"Input {inputValue} is within deadzone [{center - deadzone} - {center + deadzone}], clamping to center");
            inputValue = center;
        }
        else
        {
            debugLogger?.Log($"Input {inputValue} is outside deadzone, processing normally");
        }

        float normalized = ((float)inputValue - center) / center;
        debugLogger?.Log($"After centering: normalized = ({inputValue} - {center}) / {center} = {normalized:F3}");

        normalized *= (float)SensitivitySlider.Value;
        debugLogger?.Log($"After sensitivity: normalized *= {SensitivitySlider.Value:F1} = {normalized:F3}");

        if (InvertCheckBox.IsChecked ?? false)
        {
            normalized = -normalized;
            debugLogger?.Log($"After invert: normalized = -{normalized:F3} = {normalized:F3}");
        }

        short outputValue = (short)(normalized * 127.0f);
        debugLogger?.Log($"Final output: ({normalized:F3} * 127) = {outputValue}");

        OutputTextBox.Text = $"{outputValue} (0x{outputValue:X4})";
        debugLogger?.Log($"✓ Test calculation complete: {outputValue}");
    }

    private void DeadzoneSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (sender is Slider slider && DeadzoneValue != null)
        {
            DeadzoneValue.Text = ((int)slider.Value).ToString();
        }
    }

    private void SensitivitySlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (sender is Slider slider && SensitivityValue != null)
        {
            SensitivityValue.Text = slider.Value.ToString("F1");
        }
    }

    private void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyConfiguration();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshConfiguration();
    }

    private void TestButton_Click(object sender, RoutedEventArgs e)
    {
        TestValue();
    }

    // Virtual device variables
    private bool virtualDeviceActive = false;
    private Task? virtualDeviceTask;

    private void LoadProfiles()
    {
        if (ProfilesComboBox != null)
        {
            ProfilesComboBox.Items.Clear();
            foreach (var file in Directory.GetFiles(profilesDir, "*.json"))
            {
                ProfilesComboBox.Items.Add(System.IO.Path.GetFileNameWithoutExtension(file));
            }
        }
    }

    private void StartVirtualDevice()
    {
        if (virtualDeviceActive)
        {
            debugLogger?.Log("Virtual device already active");
            return;
        }

        debugLogger?.Log("Starting virtual device...");
        virtualDeviceActive = true;
        virtualDeviceTask = Task.Run(VirtualDeviceWorker);
    }

    private void StopVirtualDevice()
    {
        if (!virtualDeviceActive)
        {
            debugLogger?.Log("Virtual device already stopped");
            return;
        }

        debugLogger?.Log("Stopping virtual device...");
        virtualDeviceActive = false;
        virtualDeviceTask?.Wait(1000); // Wait up to 1 second for task to finish
    }


    private async Task VirtualDeviceWorker()
    {
        debugLogger?.Log("Virtual device worker started");

        // NOTE: For full virtual device functionality in games, you would need to:
        // 1. Install ViGEmBus driver (https://github.com/ViGEm/ViGEmBus)
        // 2. Create a virtual Xbox 360 controller using ViGEmClient
        // 3. Send processed values to the virtual controller

        // For now, we'll just process the data and update the UI

        IntPtr bufferPtr = Marshal.AllocHGlobal(2);
        try
        {
            while (virtualDeviceActive && deviceHandle != null && !deviceHandle.IsInvalid)
            {
                uint bytesRead;
                if (ReadFile(deviceHandle, bufferPtr, 2, out bytesRead, IntPtr.Zero) && bytesRead == 2)
                {
                    byte[] buffer = new byte[2];
                    Marshal.Copy(bufferPtr, buffer, 0, 2);
                    uint rawValue = (uint)(buffer[0] | (buffer[1] << 8));

                    // Apply the same processing as in TestValue method
                    uint center = 512;
                    uint deadzone = DeadzoneSlider != null ? (uint)DeadzoneSlider.Value : 0;
                    float sensitivity = SensitivitySlider != null ? (float)SensitivitySlider.Value : 1.0f;
                    bool invert = InvertCheckBox?.IsChecked ?? false;

                    bool inDeadzone = rawValue >= center - deadzone && rawValue <= center + deadzone;
                    if (inDeadzone)
                    {
                        rawValue = center;
                    }

                    float normalized = ((float)rawValue - center) / center;
                    normalized *= sensitivity;

                    if (invert)
                    {
                        normalized = -normalized;
                    }

                    // Convert to gamepad range (-32768 to 32767)
                    short outputValue = (short)(normalized * 32767.0f);

                    // Update debug log and UI
                    debugLogger?.Log($"Virtual device output: {outputValue}");

                    // Update the UI with the processed value
                    Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (OutputTextBox != null)
                        {
                            OutputTextBox.Text = $"{outputValue} (0x{outputValue:X4})";
                        }
                    });
                }
                else
                {
                    debugLogger?.Log("Failed to read from device for virtual device");
                }

                await Task.Delay(10); // Read every 10ms for responsive virtual device
            }
        }
        catch (Exception ex)
        {
            debugLogger?.Log($"Virtual device worker error: {ex.Message}");
        }
        finally
        {
            // Clean up resources
            Marshal.FreeHGlobal(bufferPtr);
            debugLogger?.Log("Virtual device worker stopped");
        }
    }

    private void SaveProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileNameTextBox == null || DeadzoneSlider == null || SensitivitySlider == null || InvertCheckBox == null || AxisOnlyModeCheckBox == null || VirtualDeviceModeCheckBox == null)
        {
            debugLogger?.Log("✗ Profile controls not initialized");
            ShowMessageBox("Profile not initialized.", "Error");
            return;
        }

        string name = ProfileNameTextBox.Text.Trim();
        if (string.IsNullOrEmpty(name))
        {
            debugLogger?.Log("✗ Cannot save profile: name is empty");
            ShowMessageBox("Please enter a profile name.", "Error");
            return;
        }

        HANDBRAKE_CONFIG config = new HANDBRAKE_CONFIG
        {
            Deadzone = (uint)DeadzoneSlider.Value,
            Sensitivity = (float)SensitivitySlider.Value,
            Invert = InvertCheckBox.IsChecked ?? false,
            AxisOnlyMode = AxisOnlyModeCheckBox.IsChecked ?? false
            // VirtualDeviceMode = VirtualDeviceModeCheckBox.IsChecked ?? false // Temporarily ignored
        };

        string json = JsonSerializer.Serialize(config);
        string path = System.IO.Path.Combine(profilesDir, name + ".json");

        debugLogger?.Log($"Saving profile '{name}' to {path}");
        debugLogger?.Log($"Profile data: {json}");

        try
        {
            File.WriteAllText(path, json);
            LoadProfiles();
            debugLogger?.Log("✓ Profile saved successfully");
            ShowMessageBox("Profile saved.", "Success");
        }
        catch (Exception ex)
        {
            debugLogger?.Log($"✗ Failed to save profile: {ex.Message}");
            ShowMessageBox($"Failed to save profile: {ex.Message}", "Error");
        }
    }

    private void LoadProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesComboBox == null || ProfilesComboBox.SelectedItem == null ||
            DeadzoneSlider == null || SensitivitySlider == null || InvertCheckBox == null ||
            AxisOnlyModeCheckBox == null || VirtualDeviceModeCheckBox == null)
        {
            debugLogger?.Log("✗ Profile controls not initialized");
            ShowMessageBox("Profile controls not initialized.", "Error");
            return;
        }

        string name = ProfilesComboBox.SelectedItem.ToString();
        string path = System.IO.Path.Combine(profilesDir, name + ".json");

        debugLogger?.Log($"Loading profile '{name}' from {path}");

        if (!File.Exists(path))
        {
            debugLogger?.Log("✗ Profile file not found");
            ShowMessageBox("Profile not found.", "Error");
            return;
        }

        try
        {
            string json = File.ReadAllText(path);
            debugLogger?.Log($"Profile JSON: {json}");

            HANDBRAKE_CONFIG config = JsonSerializer.Deserialize<HANDBRAKE_CONFIG>(json);

            DeadzoneSlider.Value = config.Deadzone;
            SensitivitySlider.Value = config.Sensitivity;
            InvertCheckBox.IsChecked = config.Invert;
            AxisOnlyModeCheckBox.IsChecked = config.AxisOnlyMode;
            // VirtualDeviceModeCheckBox.IsChecked = config.VirtualDeviceMode; // Temporarily ignored

            debugLogger?.Log($"✓ Profile loaded: Deadzone={config.Deadzone}, Sensitivity={config.Sensitivity:F1}, Invert={config.Invert}, AxisOnly={config.AxisOnlyMode}");
            ShowMessageBox("Profile loaded.", "Success");
        }
        catch (Exception ex)
        {
            debugLogger?.Log($"✗ Failed to load profile: {ex.Message}");
            ShowMessageBox($"Failed to load profile: {ex.Message}", "Error");
        }
    }

    private void DeleteProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesComboBox == null || ProfilesComboBox.SelectedItem == null)
        {
            debugLogger?.Log("✗ Cannot delete profile: no profile selected or controls not initialized");
            ShowMessageBox("Please select a profile to delete.", "Error");
            return;
        }

        string name = ProfilesComboBox.SelectedItem.ToString();
        string path = System.IO.Path.Combine(profilesDir, name + ".json");

        debugLogger?.Log($"Deleting profile '{name}' from {path}");

        if (File.Exists(path))
        {
            try
            {
                File.Delete(path);
                LoadProfiles();
                debugLogger?.Log("✓ Profile deleted successfully");
                ShowMessageBox("Profile deleted.", "Success");
            }
            catch (Exception ex)
            {
                debugLogger?.Log($"✗ Failed to delete profile: {ex.Message}");
                ShowMessageBox($"Failed to delete profile: {ex.Message}", "Error");
            }
        }
        else
        {
            debugLogger?.Log("✗ Profile file not found for deletion");
            ShowMessageBox("Profile not found.", "Error");
        }
    }

    private void ProfilesComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfilesComboBox != null && ProfilesComboBox.SelectedItem != null && ProfileNameTextBox != null)
        {
            ProfileNameTextBox.Text = ProfilesComboBox.SelectedItem.ToString();
        }
    }

    private async void StartMonitoringButton_Click(object sender, RoutedEventArgs e)
    {
        if (isMonitoring)
        {
            debugLogger?.Log("Monitoring already running");
            return;
        }

        if (deviceHandle == null || deviceHandle.IsInvalid)
        {
            debugLogger?.Log("✗ Cannot start monitoring: device not connected");
            ShowMessageBox("Device not connected.", "Error");
            return;
        }

        debugLogger?.Log("Starting calibration monitoring...");
        isMonitoring = true;
        monitoringTask = Task.Run(MonitorCalibration);
    }

    private async void StopMonitoringButton_Click(object sender, RoutedEventArgs e)
    {
        if (!isMonitoring)
        {
            debugLogger?.Log("Monitoring not running");
            return;
        }

        debugLogger?.Log("Stopping calibration monitoring...");
        isMonitoring = false;
        monitoringTask?.Wait();
        debugLogger?.Log("Calibration monitoring stopped");
    }

    private void AutoDeadzoneButton_Click(object sender, RoutedEventArgs e)
    {
        if (DeadzoneSlider == null)
        {
            debugLogger?.Log("✗ Deadzone slider not initialized");
            ShowMessageBox("Deadzone slider not initialized.", "Error");
            return;
        }

        // This would calculate optimal deadzone based on min/max values
        // For now, just set a reasonable default
        uint suggestedDeadzone = 50; // Could be calculated as (max-min)/10 or similar
        DeadzoneSlider.Value = suggestedDeadzone;
        debugLogger?.Log($"Auto deadzone set to: {suggestedDeadzone}");
        ShowMessageBox($"Deadzone automatically set to {suggestedDeadzone}", "Auto Deadzone");
    }



    private void ClearDebugButton_Click(object sender, RoutedEventArgs e)
    {
        debugLogger?.Clear();
    }

    private async Task MonitorCalibration()
    {
        uint minValue = uint.MaxValue;
        uint maxValue = 0;
        uint readCount = 0;

        debugLogger?.Log("Calibration monitoring started - move handbrake through full range");

        try
        {
            while (isMonitoring && deviceHandle != null && !deviceHandle.IsInvalid)
            {
                uint rawValue = ReadLiveValue();

                if (rawValue > 0)  // If we got a valid reading
                {
                    // Update min/max
                    if (rawValue < minValue) minValue = rawValue;
                    if (rawValue > maxValue) maxValue = rawValue;

                    readCount++;

                    // Update UI every 5 reads
                    if (readCount % 5 == 0)
                    {
                        uint range = (minValue < maxValue) ? maxValue - minValue : 0;
                        Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (CurrentValueText != null) CurrentValueText.Text = rawValue.ToString();
                            if (CalibrationStatsText != null) CalibrationStatsText.Text = $"Min: {minValue}, Max: {maxValue}, Range: {range}";
                        });

                        // Log progress every 50 reads
                        if (readCount % 50 == 0)
                        {
                            debugLogger?.Log($"Reading: {rawValue}, Min: {minValue}, Max: {maxValue}, Range: {range}");
                        }
                    }
                }
                else
                {
                    debugLogger?.Log("Failed to read value from device");
                }

                await Task.Delay(100);  // Read every 100ms
            }
        }
        catch (Exception ex)
        {
            debugLogger?.Log($"Calibration monitoring error: {ex.Message}");
        }
        finally
        {
            // Final stats
            uint finalRange = (minValue < maxValue) ? maxValue - minValue : 0;
            debugLogger?.Log($"Calibration complete - Min: {minValue}, Max: {maxValue}, Range: {finalRange}");

            Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (CalibrationStatsText != null) CalibrationStatsText.Text = $"Final - Min: {minValue}, Max: {maxValue}, Range: {finalRange}";
            });
        }
    }
}

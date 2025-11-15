#include "Driver.h"
#include "Trace.h"

DRIVER_INITIALIZE DriverEntry;
EVT_WDF_DRIVER_DEVICE_ADD EvtDeviceAdd;
EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL EvtIoDeviceControl;
EVT_WDF_DRIVER_UNLOAD DriverUnload;

// Filter driver functions
NTSTATUS HandleGetReportDescriptor(_In_ WDFREQUEST Request, _In_ WDFDEVICE Device);
NTSTATUS HandleReadReport(_In_ WDFREQUEST Request, _In_ WDFDEVICE Device);
NTSTATUS HandleGetConfig(_In_ WDFREQUEST Request, _In_ WDFDEVICE Device);
NTSTATUS HandleSetConfig(_In_ WDFREQUEST Request, _In_ WDFDEVICE Device);
NTSTATUS HandleReadValue(_In_ WDFREQUEST Request, _In_ WDFDEVICE Device);

WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(DEVICE_CONTEXT, GetDeviceContext)

// Global variables with synchronization
WDFDRIVER g_WdfDriver = NULL;
WDFDEVICE g_FilterDevice = NULL;
WDFSPINLOCK g_DeviceLock = NULL;  // Protects access to g_FilterDevice

// Kernel-safe substring search function with length limits
BOOLEAN ContainsSubstring(_In_ PCWSTR str, _In_ SIZE_T strLen, _In_ PCWSTR substr, _In_ SIZE_T substrLen)
{
    if (substrLen > strLen || substrLen == 0) {
        return FALSE;
    }

    for (SIZE_T i = 0; i <= strLen - substrLen; i++) {
        if (wcsncmp(&str[i], substr, substrLen) == 0) {
            return TRUE;
        }
    }

    return FALSE;
}

NTSTATUS ReadConfigFromRegistry(_In_ WDFDEVICE Device);
NTSTATUS WriteConfigToRegistry(_In_ WDFDEVICE Device);
NTSTATUS CreateControlDevice(void);

VOID ControlDeviceCleanup(_In_ WDFOBJECT Object);
VOID ControlDeviceShutdown(_In_ WDFDEVICE ControlDevice);
VOID ControlDeviceIoDeviceControl(_In_ WDFQUEUE Queue, _In_ WDFREQUEST Request, _In_ size_t OutputBufferLength, _In_ size_t InputBufferLength, _In_ ULONG IoControlCode);

NTSTATUS
DriverEntry(
    _In_ PDRIVER_OBJECT DriverObject,
    _In_ PUNICODE_STRING RegistryPath
)
{
    WDF_DRIVER_CONFIG config;
    NTSTATUS status;

    WDF_DRIVER_CONFIG_INIT(&config, EvtDeviceAdd);
    config.EvtDriverUnload = DriverUnload;

    status = WdfDriverCreate(DriverObject, RegistryPath, WDF_NO_OBJECT_ATTRIBUTES, &config, &g_WdfDriver);

    if (!NT_SUCCESS(status)) {
        return status;
    }

    // Create a spinlock to protect global device access
    status = WdfSpinLockCreate(WDF_NO_OBJECT_ATTRIBUTES, &g_DeviceLock);
    if (!NT_SUCCESS(status)) {
        DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_ERROR_LEVEL, "Failed to create device lock: 0x%X\n", status);
        return status;
    }

    // Create the control device during driver initialization
    status = CreateControlDevice();
    if (!NT_SUCCESS(status)) {
        DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_ERROR_LEVEL, "Failed to create control device in DriverEntry: 0x%X\n", status);
        // Don't fail driver load if control device fails
    }

    return status;
}

NTSTATUS
EvtDeviceAdd(
    _In_ WDFDRIVER Driver,
    _Inout_ PWDFDEVICE_INIT DeviceInit
)
{
    NTSTATUS status;
    WDFDEVICE device;
    WDF_IO_QUEUE_CONFIG queueConfig;
    WDF_OBJECT_ATTRIBUTES attributes;

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attributes, DEVICE_CONTEXT);

    // Validate hardware ID to ensure we only attach to intended devices
    {
        NTSTATUS hwidStatus;
        WDFMEMORY hwidMemory;
        PCWSTR expectedHwid = L"USB\\VID_1A86&PID_6D3A";  // Expected hardware ID

        hwidStatus = WdfFdoInitQueryProperty(DeviceInit,
                                           DevicePropertyHardwareID,
                                           NonPagedPool,
                                           WDF_NO_OBJECT_ATTRIBUTES,
                                           &hwidMemory);

        if (NT_SUCCESS(hwidStatus)) {
            // Get the size of the hardware ID string
            size_t bufferSize;
            WDFMEMORY_OFFSET offset = {0, 0};
            hwidStatus = WdfMemoryCopyToBuffer(hwidMemory, &offset, NULL, 0);

            if (hwidStatus == STATUS_BUFFER_TOO_SMALL) {
                // Get the required buffer size
                bufferSize = offset.BufferLength;

                // Allocate buffer for the hardware ID string (add space for null terminator)
                PWSTR hwidBuffer = (PWSTR)ExAllocatePoolWithTag(NonPagedPool, bufferSize + sizeof(WCHAR), 'HWID');
                if (hwidBuffer != NULL) {
                    // Initialize buffer to zero
                    RtlZeroMemory(hwidBuffer, bufferSize + sizeof(WCHAR));

                    // Copy the hardware ID string
                    offset.BufferLength = bufferSize;
                    hwidStatus = WdfMemoryCopyToBuffer(hwidMemory, &offset, hwidBuffer, bufferSize);

                    if (NT_SUCCESS(hwidStatus)) {
                        // Safe null termination - calculate actual buffer size in WCHARs
                        SIZE_T hwidBufferSize = bufferSize / sizeof(WCHAR);
                        if (hwidBufferSize > 0) {
                            hwidBuffer[hwidBufferSize] = L'\0';  // Proper null termination
                        }

                        // Calculate string length safely
                        SIZE_T hwidLen = 0;
                        while (hwidLen < hwidBufferSize && hwidBuffer[hwidLen] != L'\0') {
                            hwidLen++;
                        }

                        // Check if hardware ID contains expected VID/PID using kernel-safe function
                        BOOLEAN isValidDevice = FALSE;
                        PCWSTR vidStr = L"VID_1A86";
                        PCWSTR pidStr = L"PID_6D3A";
                        SIZE_T vidLen = wcslen(vidStr);
                        SIZE_T pidLen = wcslen(pidStr);

                        if (ContainsSubstring(hwidBuffer, hwidLen, vidStr, vidLen) &&
                            ContainsSubstring(hwidBuffer, hwidLen, pidStr, pidLen)) {
                            isValidDevice = TRUE;
                        }

                        if (isValidDevice) {
                            DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL,
                                      "Attaching to valid analog handbrake device: %S\n", hwidBuffer);
                        } else {
                            DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_ERROR_LEVEL,
                                      "Rejecting non-analog handbrake device: %S\n", hwidBuffer);
                            // Free the buffer before returning
                            ExFreePoolWithTag(hwidBuffer, 'HWID');
                            return STATUS_UNSUCCESSFUL;  // Reject the device
                        }
                    }

                    // Free the allocated buffer
                    ExFreePoolWithTag(hwidBuffer, 'HWID');
                } else {
                    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_WARNING_LEVEL,
                              "Failed to allocate buffer for hardware ID validation\n");
                }
            } else {
                DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_WARNING_LEVEL,
                          "Unexpected error getting hardware ID size: 0x%X\n", hwidStatus);
            }
        } else {
            DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_WARNING_LEVEL,
                      "Could not query hardware ID: 0x%X\n", hwidStatus);
        }
    }

    // Set as filter
    WdfFdoInitSetFilter(DeviceInit);

    status = WdfDeviceCreate(&DeviceInit, &attributes, &device);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    // Read configuration from registry
    status = ReadConfigFromRegistry(device);
    if (!NT_SUCCESS(status)) {
        // Use defaults if registry read fails
        PDEVICE_CONTEXT context = GetDeviceContext(device);
        context->Config.Deadzone = 0;
        context->Config.Sensitivity = 1.0f;
        context->Config.Invert = FALSE;
        context->Config.AxisOnlyMode = FALSE;
    }

    // Initialize the report queue for processing reports
    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchParallel);
    queueConfig.EvtIoDeviceControl = EvtIoDeviceControl;

    status = WdfIoQueueCreate(device, &queueConfig, WDF_NO_OBJECT_ATTRIBUTES, WDF_NO_HANDLE);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    // Store the filter device globally for the control device to access (thread-safe)
    WdfSpinLockAcquire(g_DeviceLock);
    g_FilterDevice = device;
    WdfSpinLockRelease(g_DeviceLock);

    return status;
}

VOID
EvtIoDeviceControl(
    _In_ WDFQUEUE Queue,
    _In_ WDFREQUEST Request,
    _In_ size_t OutputBufferLength,
    _In_ size_t InputBufferLength,
    _In_ ULONG IoControlCode
)
{
    WDFDEVICE device = WdfIoQueueGetDevice(Queue);
    NTSTATUS status;

    switch (IoControlCode) {
    case IOCTL_HID_GET_REPORT_DESCRIPTOR:
        status = HandleGetReportDescriptor(Request, device);
        break;
    case IOCTL_HID_READ_REPORT:
        status = HandleReadReport(Request, device);
        break;
    case IOCTL_HANDBRAKE_GET_CONFIG:
        status = HandleGetConfig(Request, device);
        break;
    case IOCTL_HANDBRAKE_SET_CONFIG:
        status = HandleSetConfig(Request, device);
        break;
    case IOCTL_HANDBRAKE_READ_VALUE:
        status = HandleReadValue(Request, device);
        break;
    default:
        // Forward to lower driver
        WDF_REQUEST_SEND_OPTIONS options;
        WDF_REQUEST_SEND_OPTIONS_INIT(&options, WDF_REQUEST_SEND_OPTION_SEND_AND_FORGET);
        if (!WdfRequestSend(Request, WdfDeviceGetIoTarget(device), &options)) {
            WdfRequestComplete(Request, STATUS_UNSUCCESSFUL);
        }
        return;
    }
}

// Custom HID descriptor for a joystick with Y-axis and button
// This defines the device as an axis input device with optional button
static UCHAR CustomJoystickDescriptor[] = {
    // Usage Page (Generic Desktop)
    0x05, 0x01,
    // Usage (Joystick)
    0x09, 0x04,
    // Collection (Application)
    0xA1, 0x01,
    // Usage Page (Generic Desktop)
    0x05, 0x01,
    // Usage (Slider)
    0x09, 0x36,
    // Logical Minimum (-127)
    0x15, 0x81,
    // Logical Maximum (127)
    0x25, 0x7F,
    // Report Size (8)
    0x75, 0x08,
    // Report Count (1)
    0x95, 0x01,
    // Input (Data,Var,Abs)
    0x81, 0x02,
    // Usage Page (Button)
    0x05, 0x09,
    // Usage (Button 1)
    0x09, 0x01,
    // Logical Minimum (0)
    0x15, 0x00,
    // Logical Maximum (1)
    0x25, 0x01,
    // Report Size (8)
    0x75, 0x08,
    // Report Count (1)
    0x95, 0x01,
    // Input (Data,Var,Abs)
    0x81, 0x02,
    // End Collection
    0xC0
};



NTSTATUS
HandleGetReportDescriptor(
    _In_ WDFREQUEST Request,
    _In_ WDFDEVICE Device
)
{
    NTSTATUS status;
    WDF_REQUEST_SEND_OPTIONS options;
    PVOID buffer;
    size_t length;

    // First, forward request to lower driver to get original descriptor
    WDF_REQUEST_SEND_OPTIONS_INIT(&options, WDF_REQUEST_SEND_OPTION_SYNCHRONOUS);

    status = WdfRequestSend(Request, WdfDeviceGetIoTarget(Device), &options);
    if (!NT_SUCCESS(status)) {
        WdfRequestComplete(Request, status);
        return status;
    }

    // Get the output buffer with the original descriptor
    status = WdfRequestRetrieveOutputBuffer(Request, 0, &buffer, &length);
    if (!NT_SUCCESS(status)) {
        WdfRequestComplete(Request, status);
        return status;
    }

    if (length == 0 || buffer == NULL) {
        WdfRequestCompleteWithInformation(Request, STATUS_SUCCESS, length);
        return STATUS_SUCCESS;
    }

    PUCHAR desc = (PUCHAR)buffer;

    // DEBUG: Log the raw descriptor to debug output
    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL,
        "===== RAW HID DESCRIPTOR (Length: %zu bytes) =====\n", length);
    for (size_t i = 0; i < length && i < 256; i++) {  // Limit debug output
        DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL, "%02X ", desc[i]);
        if ((i + 1) % 16 == 0) {
            DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL, "\n");
        }
    }
    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL, "\n===== END RAW DESCRIPTOR =====\n");

    // Check if the buffer is large enough for our custom descriptor
    if (length >= sizeof(CustomJoystickDescriptor)) {
        // Safe to replace the descriptor
        RtlCopyMemory(buffer, CustomJoystickDescriptor, sizeof(CustomJoystickDescriptor));

        DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL,
            "Replaced HID descriptor with custom joystick descriptor (size: %zu)\n", sizeof(CustomJoystickDescriptor));

        WdfRequestCompleteWithInformation(Request, STATUS_SUCCESS, sizeof(CustomJoystickDescriptor));
    } else {
        // Buffer too small for our custom descriptor - return original length
        DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_WARNING_LEVEL,
            "Buffer too small for custom descriptor (need: %zu, have: %zu)\n",
            sizeof(CustomJoystickDescriptor), length);
        WdfRequestCompleteWithInformation(Request, STATUS_SUCCESS, length);
    }

    return STATUS_SUCCESS;
}

NTSTATUS
HandleGetConfig(
    _In_ WDFREQUEST Request,
    _In_ WDFDEVICE Device
)
{
    NTSTATUS status;
    PDEVICE_CONTEXT context = GetDeviceContext(Device);
    PHANDBRAKE_CONFIG config;
    size_t length;

    status = WdfRequestRetrieveOutputBuffer(Request, sizeof(HANDBRAKE_CONFIG), &config, &length);
    if (!NT_SUCCESS(status)) {
        WdfRequestComplete(Request, status);
        return status;
    }

    RtlCopyMemory(config, &context->Config, sizeof(HANDBRAKE_CONFIG));
    WdfRequestCompleteWithInformation(Request, STATUS_SUCCESS, sizeof(HANDBRAKE_CONFIG));
    return STATUS_SUCCESS;
}

NTSTATUS
HandleSetConfig(
    _In_ WDFREQUEST Request,
    _In_ WDFDEVICE Device
)
{
    NTSTATUS status;
    PDEVICE_CONTEXT context = GetDeviceContext(Device);
    PHANDBRAKE_CONFIG config;
    size_t length;

    status = WdfRequestRetrieveInputBuffer(Request, sizeof(HANDBRAKE_CONFIG), &config, &length);
    if (!NT_SUCCESS(status)) {
        WdfRequestComplete(Request, status);
        return status;
    }

    // Validate parameters
    if (config->Deadzone > 511 || config->Sensitivity < 0.1f || config->Sensitivity > 5.0f) {
        WdfRequestComplete(Request, STATUS_INVALID_PARAMETER);
        return STATUS_INVALID_PARAMETER;
    }

    RtlCopyMemory(&context->Config, config, sizeof(HANDBRAKE_CONFIG));

    // Save to registry
    WriteConfigToRegistry(Device);

    WdfRequestComplete(Request, STATUS_SUCCESS);
    return STATUS_SUCCESS;
}

NTSTATUS
ReadConfigFromRegistry(
    _In_ WDFDEVICE Device
)
{
    NTSTATUS status;
    WDFKEY key;
    PDEVICE_CONTEXT context = GetDeviceContext(Device);
    UNICODE_STRING valueName;
    ULONG value;

    status = WdfDeviceOpenRegistryKey(Device, PLUGPLAY_REGKEY_DEVICE, KEY_READ, WDF_NO_OBJECT_ATTRIBUTES, &key);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    // Read Deadzone
    RtlInitUnicodeString(&valueName, L"Deadzone");
    status = WdfRegistryQueryULong(key, &valueName, &value);
    if (NT_SUCCESS(status)) {
        context->Config.Deadzone = value;
    } else {
        context->Config.Deadzone = 0;
    }

    // Read Sensitivity
    RtlInitUnicodeString(&valueName, L"Sensitivity");
    status = WdfRegistryQueryULong(key, &valueName, &value);
    if (NT_SUCCESS(status)) {
        // Convert from integer representation (multiply by 100)
        context->Config.Sensitivity = (float)value / 100.0f;
    } else {
        context->Config.Sensitivity = 1.0f;
    }

    // Read Invert
    RtlInitUnicodeString(&valueName, L"Invert");
    status = WdfRegistryQueryULong(key, &valueName, &value);
    if (NT_SUCCESS(status)) {
        context->Config.Invert = (BOOLEAN)value;
    } else {
        context->Config.Invert = FALSE;
    }

    // Read AxisOnlyMode
    RtlInitUnicodeString(&valueName, L"AxisOnlyMode");
    status = WdfRegistryQueryULong(key, &valueName, &value);
    if (NT_SUCCESS(status)) {
        context->Config.AxisOnlyMode = (BOOLEAN)value;
    } else {
        context->Config.AxisOnlyMode = FALSE;
    }

    WdfRegistryClose(key);
    return STATUS_SUCCESS;
}

NTSTATUS
WriteConfigToRegistry(
    _In_ WDFDEVICE Device
)
{
    NTSTATUS status;
    WDFKEY key;
    PDEVICE_CONTEXT context = GetDeviceContext(Device);
    UNICODE_STRING valueName;

    status = WdfDeviceOpenRegistryKey(Device, PLUGPLAY_REGKEY_DEVICE, KEY_WRITE, WDF_NO_OBJECT_ATTRIBUTES, &key);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    // Write Deadzone
    RtlInitUnicodeString(&valueName, L"Deadzone");
    status = WdfRegistryAssignULong(key, &valueName, context->Config.Deadzone);
    if (!NT_SUCCESS(status)) {
        WdfRegistryClose(key);
        return status;
    }

    // Write Sensitivity (convert to integer)
    RtlInitUnicodeString(&valueName, L"Sensitivity");
    status = WdfRegistryAssignULong(key, &valueName, (ULONG)(context->Config.Sensitivity * 100.0f));
    if (!NT_SUCCESS(status)) {
        WdfRegistryClose(key);
        return status;
    }

    // Write Invert
    RtlInitUnicodeString(&valueName, L"Invert");
    status = WdfRegistryAssignULong(key, &valueName, (ULONG)context->Config.Invert);
    if (!NT_SUCCESS(status)) {
        WdfRegistryClose(key);
        return status;
    }

    // Write AxisOnlyMode
    RtlInitUnicodeString(&valueName, L"AxisOnlyMode");
    status = WdfRegistryAssignULong(key, &valueName, (ULONG)context->Config.AxisOnlyMode);
    if (!NT_SUCCESS(status)) {
        WdfRegistryClose(key);
        return status;
    }

    WdfRegistryClose(key);
    return STATUS_SUCCESS;
}



NTSTATUS
HandleReadReport(
    _In_ WDFREQUEST Request,
    _In_ WDFDEVICE Device
)
{
    NTSTATUS status;
    WDF_REQUEST_SEND_OPTIONS options;
    PDEVICE_CONTEXT context = GetDeviceContext(Device);

    WDF_REQUEST_SEND_OPTIONS_INIT(&options, WDF_REQUEST_SEND_OPTION_SYNCHRONOUS);

    status = WdfRequestSend(Request, WdfDeviceGetIoTarget(Device), &options);
    if (!NT_SUCCESS(status)) {
        WdfRequestComplete(Request, status);
        return status;
    }

    // Retrieve output buffer
    PVOID buffer;
    size_t length;
    status = WdfRequestRetrieveOutputBuffer(Request, 0, &buffer, &length);
    if (!NT_SUCCESS(status)) {
        WdfRequestComplete(Request, status);
        return status;
    }

    // Safety check - make sure buffer is large enough (at least 2 bytes for our data)
    if (length < 2 || buffer == NULL) {
        WdfRequestCompleteWithInformation(Request, STATUS_BUFFER_TOO_SMALL, length);
        return STATUS_BUFFER_TOO_SMALL;
    }

    // Get raw value from first 2 bytes (little-endian)
    PUCHAR rawBuffer = (PUCHAR)buffer;
    USHORT rawValue = rawBuffer[0] | (rawBuffer[1] << 8);

    // Clamp to valid range (0-1023 for 10-bit ADC)
    if (rawValue > 1023) rawValue = 1023;

    // Apply deadzone
    LONG center = 512;
    LONG deadzone = (LONG)context->Config.Deadzone;
    if (rawValue >= center - deadzone && rawValue <= center + deadzone) {
        rawValue = (USHORT)center;
    }

    // Normalize to -1.0 to 1.0
    float normalized = ((float)rawValue - (float)center) / (float)center;

    // Apply sensitivity
    normalized *= context->Config.Sensitivity;

    // Apply invert
    if (context->Config.Invert) {
        normalized = -normalized;
    }

    // Convert to signed byte range (-127 to 127) for Y-axis
    char remapped = (char)(normalized * 127.0f);

    // Write back to buffer with bounds checking
    rawBuffer[0] = (UCHAR)remapped;

    // Handle AxisOnlyMode: zero button byte when enabled
    if (context->Config.AxisOnlyMode) {
        rawBuffer[1] = 0;  // Zero button byte in AxisOnlyMode
        DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL,
            "AxisOnlyMode enabled: zeroing button byte\n");
    } else {
        // In normal mode, allow button data (though we don't process it)
        rawBuffer[1] = 0;  // For now, always zero since we don't have button input
    }

    // Store the processed value for GUI to read (with bounds check)
    if (length >= 2) {
        context->LastProcessedValue[0] = (UCHAR)remapped;
        context->LastProcessedValue[1] = rawBuffer[1];
    }

    WdfRequestCompleteWithInformation(Request, STATUS_SUCCESS, length);
    return STATUS_SUCCESS;
}



NTSTATUS
HandleReadValue(
    _In_ WDFREQUEST Request,
    _In_ WDFDEVICE Device
)
{
    NTSTATUS status;
    PDEVICE_CONTEXT context = GetDeviceContext(Device);
    PUCHAR buffer;
    size_t length;

    status = WdfRequestRetrieveOutputBuffer(Request, 2, &buffer, &length);
    if (!NT_SUCCESS(status)) {
        WdfRequestComplete(Request, status);
        return status;
    }

    buffer[0] = context->LastProcessedValue[0];
    buffer[1] = context->LastProcessedValue[1];

    WdfRequestCompleteWithInformation(Request, STATUS_SUCCESS, 2);
    return STATUS_SUCCESS;
}

NTSTATUS
CreateControlDevice(
    void
)
{
    NTSTATUS status;
    WDFDEVICE controlDevice;
    PWDFDEVICE_INIT deviceInit = NULL;
    WDF_OBJECT_ATTRIBUTES attributes;
    WDF_IO_QUEUE_CONFIG queueConfig;
    UNICODE_STRING deviceName;
    UNICODE_STRING symbolicLinkName;

    // Create a new device init for the control device
    deviceInit = WdfControlDeviceInitAllocate(g_WdfDriver, WDF_NO_OBJECT_ATTRIBUTES);
    if (deviceInit == NULL) {
        status = STATUS_INSUFFICIENT_RESOURCES;
        goto Error;
    }

    // Set the device name
    RtlInitUnicodeString(&deviceName, L"\\Device\\analogHandbrake");
    status = WdfDeviceInitAssignName(deviceInit, &deviceName);
    if (!NT_SUCCESS(status)) {
        goto Error;
    }

    // Set device type
    WdfDeviceInitSetDeviceType(deviceInit, FILE_DEVICE_UNKNOWN);
    WdfDeviceInitSetCharacteristics(deviceInit, FILE_DEVICE_SECURE_OPEN, FALSE);

    // Create the control device
    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.EvtCleanupCallback = ControlDeviceCleanup;

    status = WdfDeviceCreate(&deviceInit, &attributes, &controlDevice);
    if (!NT_SUCCESS(status)) {
        goto Error;
    }

    // Create a symbolic link for user-mode access
    RtlInitUnicodeString(&symbolicLinkName, L"\\DosDevices\\analogHandbrake");
    status = WdfDeviceCreateSymbolicLink(controlDevice, &symbolicLinkName);
    if (!NT_SUCCESS(status)) {
        goto Error;
    }

    // Configure the default queue for the control device
    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchParallel);
    queueConfig.EvtIoDeviceControl = ControlDeviceIoDeviceControl;

    status = WdfIoQueueCreate(controlDevice, &queueConfig, WDF_NO_OBJECT_ATTRIBUTES, WDF_NO_HANDLE);
    if (!NT_SUCCESS(status)) {
        goto Error;
    }

    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL, "Control device created successfully in DriverEntry\n");

    // Mark the device init as successful
    WdfControlDeviceInitSetShutdownNotification(deviceInit, ControlDeviceShutdown, g_WdfDriver);

    // Control device created successfully
    WdfDeviceSetAlignmentRequirement(controlDevice, FILE_BYTE_ALIGNMENT);
    return STATUS_SUCCESS;

Error:
    if (deviceInit != NULL) {
        WdfDeviceInitFree(deviceInit);
    }
    return status;
}

VOID
ControlDeviceCleanup(
    _In_ WDFOBJECT Object
)
{
    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL, "Control device cleanup\n");
}

VOID
ControlDeviceShutdown(
    _In_ WDFDEVICE ControlDevice
)
{
    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL, "Control device shutdown\n");
}

VOID
ControlDeviceIoDeviceControl(
    _In_ WDFQUEUE Queue,
    _In_ WDFREQUEST Request,
    _In_ size_t OutputBufferLength,
    _In_ size_t InputBufferLength,
    _In_ ULONG IoControlCode
)
{
    NTSTATUS status;
    WDFDEVICE filterDevice;

    // Safely access the global filter device with spinlock protection
    WdfSpinLockAcquire(g_DeviceLock);
    filterDevice = g_FilterDevice;
    WdfSpinLockRelease(g_DeviceLock);

    // Forward the request to the filter device
    if (filterDevice != NULL) {
        WDF_REQUEST_SEND_OPTIONS options;
        WDF_REQUEST_SEND_OPTIONS_INIT(&options, WDF_REQUEST_SEND_OPTION_SYNCHRONOUS);

        status = WdfRequestSend(Request, WdfDeviceGetIoTarget(filterDevice), &options);
        if (!NT_SUCCESS(status)) {
            WdfRequestComplete(Request, status);
        }
    } else {
        WdfRequestComplete(Request, STATUS_DEVICE_NOT_READY);
    }
}

VOID
DriverUnload(
    _In_ WDFDRIVER Driver
)
{
    UNREFERENCED_PARAMETER(Driver);

    // Clean up the spinlock if it was created
    if (g_DeviceLock != NULL) {
        WdfObjectDelete(g_DeviceLock);
        g_DeviceLock = NULL;
    }

    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL, "Driver unloaded successfully\n");
}

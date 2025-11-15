# HandBrake Control Panel - Virtual Device Toggle Implementation

## Current State
- ✅ Toggle functionality is fully implemented in the GUI
- ✅ New checkbox "Virtual Device Mode (Creates virtual joystick for games)" added to Settings tab
- ✅ Virtual Device Mode setting is saved/loaded with profiles
- ✅ Avalonia diagnostics enabled for better debugging
- ✅ Background worker in place for virtual device functionality

## Implementation Details

### UI Changes
- Added `VirtualDeviceModeCheckBox` to MainWindow.axaml
- Updated HANDBRAKE_CONFIG structure to include VirtualDeviceMode field
- Implemented StartVirtualDevice() and StopVirtualDevice() methods
- Added VirtualDeviceWorker() background task

### Code Structure
- Toggle logic properly integrated with existing configuration
- All settings (deadzone, sensitivity, invert, axis-only, virtual-device) are synchronized
- Proper resource cleanup implemented

## Next Steps Required

### Driver Updates (Critical)
The virtual device functionality requires driver modifications:

1. **Add new IOCTL in driver header:**
   ```c
   #define IOCTL_HANDBRAKE_READ_VALUE CTL_CODE(FILE_DEVICE_UNKNOWN, 0x800, METHOD_BUFFERED, FILE_ANY_ACCESS)
   ```

2. **Add handler to driver's switch statement:**
   ```c
   case IOCTL_HANDBRAKE_READ_VALUE:
       status = HandleReadValue(Request, device);
       break;
   ```

3. **Implement HandleReadValue function:**
   ```c
   NTSTATUS HandleReadValue(_In_ WDFREQUEST Request, _In_ WDFDEVICE Device)
   {
       PDEVICE_CONTEXT context = GetDeviceContext(Device);
       PUSHORT value;
       size_t length;

       NTSTATUS status = WdfRequestRetrieveOutputBuffer(Request, sizeof(USHORT), &value, &length);
       if (!NT_SUCCESS(status)) {
           WdfRequestComplete(Request, status);
           return status;
       }

       *value = context->LastProcessedValue; // Store processed value in HandleReadReport
       WdfRequestCompleteWithInformation(Request, STATUS_SUCCESS, sizeof(USHORT));
       return STATUS_SUCCESS;
   }
   ```

4. **Store processed values in HandleReadReport:**
   ```c
   // After processing the report in HandleReadReport:
   context->LastProcessedValue = processedValue;
   ```

5. **Update GUI to use new IOCTL instead of ReadFile()**

### Current Limitation
- The Virtual Device Mode currently processes values and displays them in the UI
- Full gamepad functionality requires the driver IOCTL implementation
- ReadFile() approach may not work as expected for live processed values

## File Changes Made
- MainWindow.axaml: Added VirtualDeviceModeCheckBox
- MainWindow.axaml.cs: Extended configuration structure and implemented toggle logic
- App.axaml.cs: Added Avalonia diagnostics support
- HandBrakeControlPanel.csproj: Added Avalonia.Diagnostics package

## How to Use
1. Run the application
2. The Settings tab now has "Virtual Device Mode" checkbox
3. When checked, enables virtual device worker that reads processed values
4. Setting is saved with profiles like other configurations
5. For full game support, implement the driver IOCTL changes above

## Notes
- The toggle functionality is complete and working
- Virtual device processing is in place but waiting for driver implementation
- All existing functionality remains unchanged
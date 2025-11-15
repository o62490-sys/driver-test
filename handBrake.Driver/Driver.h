#ifndef _HAND_BRAKE_FILTER_H_
#define _HAND_BRAKE_FILTER_H_

#include <ntddk.h>
#include <wdf.h>
#include <hidport.h>
#include <hidclass.h>
#include <initguid.h>

#include "Trace.h"

// Missing WDF/HID definitions
#ifndef FILE_DEVICE_HID
#define FILE_DEVICE_HID 0x0000000b
#endif

// HID Interface GUID
DEFINE_GUID(GUID_DEVINTERFACE_HID, 0x4d1e55b2, 0xf16f, 0x11cf, 0x88, 0xcb, 0x00, 0x11, 0x11, 0x00, 0x00, 0x30);

// IOCTL definitions for configuration
#define IOCTL_HANDBRAKE_GET_CONFIG CTL_CODE(FILE_DEVICE_UNKNOWN, 0x800, METHOD_BUFFERED, FILE_ANY_ACCESS)
#define IOCTL_HANDBRAKE_SET_CONFIG CTL_CODE(FILE_DEVICE_UNKNOWN, 0x801, METHOD_BUFFERED, FILE_ANY_ACCESS)
#define IOCTL_HANDBRAKE_READ_VALUE CTL_CODE(FILE_DEVICE_UNKNOWN, 0x802, METHOD_BUFFERED, FILE_ANY_ACCESS)

// Configuration structure
typedef struct _HANDBRAKE_CONFIG {
    ULONG Deadzone;        // Deadzone value (0-511, center is 512)
    float Sensitivity;     // Sensitivity multiplier (0.1 - 5.0)
    BOOLEAN Invert;        // Invert axis
    BOOLEAN AxisOnlyMode;  // Suppress button data in reports
} HANDBRAKE_CONFIG, *PHANDBRAKE_CONFIG;

// Forward declaration
typedef struct _VIRTUAL_DEVICE_CONTEXT *PVIRTUAL_DEVICE_CONTEXT;

// Device context structure
typedef struct _DEVICE_CONTEXT {
    HANDBRAKE_CONFIG Config;
    UCHAR LastProcessedValue[2];  // Stores last processed axis value
} DEVICE_CONTEXT, *PDEVICE_CONTEXT;

#endif // _HAND_BRAKE_FILTER_H_

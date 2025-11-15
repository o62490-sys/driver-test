# Analog Handbrake Filter Driver

## Overview

The Analog Handbrake Filter Driver is a Windows kernel-mode driver that acts as a filter for a USB analog handbrake device. It intercepts HID (Human Interface Device) communication between the handbrake hardware and the operating system to provide enhanced functionality and configuration options.

## Purpose

This driver allows users to:
- Calibrate and configure their analog handbrake device
- Adjust deadzone, sensitivity, and inversion settings
- Convert the handbrake input to a standard joystick format for gaming compatibility
- Enable axis-only mode to suppress button data

## Features

- **Filter Driver**: Intercepts and modifies HID reports without interfering with the main device functionality
- **Runtime Configuration**: Supports dynamic configuration via IOCTL calls
- **Registry Integration**: Persists configuration settings between reboots
- **HID Descriptor Modification**: Replaces the device's HID descriptor to present it as a joystick to applications
- **Control Device Interface**: Provides a control device for GUI applications to communicate with the driver

## Supported Operations

- `IOCTL_HANDBRAKE_GET_CONFIG`: Retrieve current configuration
- `IOCTL_HANDBRAKE_SET_CONFIG`: Update configuration
- `IOCTL_HANDBRAKE_READ_VALUE`: Read processed handbrake value
- Standard HID communication (GET_REPORT_DESCRIPTOR, READ_REPORT)

## Process Flow

```mermaid
graph TD
    A[USB Analog Handbrake Device] --> B[HID Class Driver]
    B --> C[Analog Handbrake Filter Driver]
    C --> D[User Applications]
    
    C -->|HID Descriptor Modification| E[Present as Joystick]
    C -->|Configuration| F[Registry Storage]
    C -->|Control Interface| G[Configuration GUI]
    
    G -->|IOCTL Commands| C
    F -->|Load on Start| C
    
    style A fill:#e1f5fe
    style D fill:#e1f5fe
    style C fill:#fff3e0
    style E fill:#f3e5f5
```

## Hardware Support

The driver is specifically designed for devices with the following hardware ID:
- USB\\VID_1A86&PID_6D3A (or similar analog handbrake devices)

## Configuration Parameters

- **Deadzone**: Range 0-511, center is 512
- **Sensitivity**: Multiplier 0.1 - 5.0
- **Invert**: Boolean to invert axis direction
- **AxisOnlyMode**: Suppress button data in reports

## Installation

1. Install the driver using the provided INF file
2. The driver will automatically attach to compatible devices
3. Use the configuration GUI to adjust settings

## Safety

This driver includes memory safety checks to prevent buffer overflows and crashes. All buffer operations include proper bounds checking.

## Build Requirements

- Windows Driver Kit (WDK)
- Visual Studio with C++ support
- KMDF version 1.15 or higher
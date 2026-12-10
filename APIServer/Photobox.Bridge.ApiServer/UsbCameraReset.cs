// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (c) 2026 Andreas Rottmann
//
// Cross-platform placeholder for the optional USB camera recovery escalation.
using Serilog;

namespace Photobox.Bridge.ApiServer;

/// <summary>
/// The previous implementation used Windows WMI and Configuration Manager APIs. A Linux
/// service must not attempt an equivalent device reset without an explicitly configured,
/// privileged host integration. Recovery therefore remains the responsibility of the
/// deployed camera worker or the host's device-management setup.
/// </summary>
public static class UsbCameraReset
{
    public static (int found, int resetOk) ResetCameraClassDevices(Serilog.ILogger log)
    {
        log.Warning(
            "UsbCameraReset is unavailable on Linux: no USB device was reset. " +
            "Configure recovery in the Linux camera worker or host device manager.");
        return (0, 0);
    }
}

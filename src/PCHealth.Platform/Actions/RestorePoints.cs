using System.Management;
using PCHealth.Core;

namespace PCHealth.Platform.Actions;

/// <summary>Creates System Restore points (admin). Used before any system-level change.</summary>
public static class RestorePoints
{
    private const uint ModifySettings = 12;     // RESTOREPOINTINFO.dwRestorePtType
    private const uint BeginSystemChange = 100; // RESTOREPOINTINFO.dwEventType

    public static RestorePointOutcome Create(string description)
    {
        var before = Newest();
        var started = DateTimeOffset.Now;
        uint code;
        try
        {
            using var sr = new ManagementClass(@"root\default", "SystemRestore", null);
            using var inParams = sr.GetMethodParameters("CreateRestorePoint");
            inParams["Description"] = description.Length > 60 ? description[..60] : description;
            inParams["RestorePointType"] = ModifySettings;
            inParams["EventType"] = BeginSystemChange;
            using var result = sr.InvokeMethod("CreateRestorePoint", inParams, null);
            code = Convert.ToUInt32(result?["ReturnValue"] ?? 1u);
        }
        catch (ManagementException ex)
        {
            return new RestorePointOutcome(RestorePointStatus.Failed, before,
                "System Restore isn't available: " + ex.Message);
        }

        var after = Newest();
        if (after is { } a && a >= started.AddMinutes(-1))
            return new RestorePointOutcome(RestorePointStatus.Created, a, $"Restore point created at {a.LocalDateTime:t}.");

        // Windows only allows one restore point per 24 hours by default; a recent one still lets you roll back.
        if (after is { } recent && recent >= DateTimeOffset.Now.AddHours(-24))
            return new RestorePointOutcome(RestorePointStatus.RecentExists, recent,
                $"Windows allows one restore point a day; the one from {recent.LocalDateTime:g} covers this change.");

        return new RestorePointOutcome(RestorePointStatus.Failed, after,
            code is 1058 or 0x80070422
                ? "System Protection is turned off for the Windows drive, so a restore point can't be made."
                : $"Windows didn't create a restore point (code {code}). System Protection may be off for the Windows drive.");
    }

    private static DateTimeOffset? Newest()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\default", "SELECT CreationTime FROM SystemRestore");
            DateTimeOffset? newest = null;
            foreach (ManagementObject o in s.Get())
                using (o)
                    if (o["CreationTime"] is string t)
                    {
                        var dt = new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(t));
                        if (newest is null || dt > newest) newest = dt;
                    }
            return newest;
        }
        catch (ManagementException)
        {
            return null;
        }
    }
}

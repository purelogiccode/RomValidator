using System.ComponentModel;

namespace RomValidator.Services;

/// <summary>
/// Provides shared helpers for detecting common file-system error conditions.
/// </summary>
public static class FileSystemHelper
{
    private const int ErrorDiskFull = unchecked((int)0x80070070);
    private const int ErrorAccessDenied = unchecked((int)0x80070005);
    private const int Win32AccessDenied = 5;
    private const int Win32PrivilegeNotHeld = 1314;

    /// <summary>
    /// Determines whether an exception indicates that the disk is full.
    /// </summary>
    /// <param name="exception">The exception to inspect.</param>
    /// <returns>True when the exception represents a disk-full condition.</returns>
    public static bool IsDiskFullError(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception.HResult == ErrorDiskFull)
        {
            return true;
        }

        var message = exception.Message;
        return message.Contains("not enough space", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("disk full", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("ERROR_DISK_FULL", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Determines whether an exception was raised by a cloud-sync provider (for
    /// example OneDrive), typically because the provider is not running or the
    /// file is not available locally.
    /// </summary>
    /// <param name="exception">The exception to inspect.</param>
    /// <returns>True when the exception represents a cloud-file condition.</returns>
    public static bool IsCloudFileError(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (IsCloudFileHResult(current.HResult))
            {
                return true;
            }

            var message = current.Message;
            if (message.Contains("cloud file", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("cloud operation", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("cloud provider", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether an exception indicates that the application is not
    /// allowed to access a file or folder. This is usually an environment or
    /// permission problem (for example a macOS privacy restriction) rather than
    /// an application defect.
    /// </summary>
    /// <param name="exception">The exception to inspect.</param>
    /// <returns>True when the exception represents a permission problem.</returns>
    public static bool IsPermissionError(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is UnauthorizedAccessException or Win32Exception
                {
                    NativeErrorCode: Win32AccessDenied or Win32PrivilegeNotHeld
                })
            {
                return true;
            }

            if (current.HResult == ErrorAccessDenied)
            {
                return true;
            }

            var message = current.Message;
            if (message.Contains("operation not permitted", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("permission denied", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("access is denied", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("access denied", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether an exception represents a user environment condition
    /// (a cloud-only file or a permission problem) that should be reported to
    /// the user instead of being treated as an application bug.
    /// </summary>
    /// <param name="exception">The exception to inspect.</param>
    /// <returns>True when the exception is caused by the user environment.</returns>
    public static bool IsUserEnvironmentError(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return IsCloudFileError(exception) || IsPermissionError(exception);
    }

    /// <summary>
    /// Determines whether an HRESULT belongs to the Win32 cloud-file error range.
    /// </summary>
    /// <param name="hresult">The HRESULT to inspect.</param>
    /// <returns>True when the HRESULT represents a cloud-file error.</returns>
    private static bool IsCloudFileHResult(int hresult)
    {
        // Cloud-file errors are Win32 errors surfaced as 0x8007xxxx HRESULTs.
        if ((hresult & unchecked((int)0xFFFF0000)) != unchecked((int)0x80070000))
        {
            return false;
        }

        var code = hresult & 0xFFFF;
        return code is 358 or (>= 362 and <= 366) or (>= 374 and <= 383) or (>= 386 and <= 398)
            or 404 or 405 or 426 or 434 or 475 or 523;
    }
}

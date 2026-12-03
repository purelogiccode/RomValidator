using System.ComponentModel;
using System.Runtime.InteropServices;
using RomValidator.Services;
using Xunit;

namespace RomValidator.Tests.Services;

public class FileSystemHelperTests
{
    [Fact]
    public void IsDiskFullErrorReturnsTrueForDiskFullHResult()
    {
        var exception = Marshal.GetExceptionForHR(unchecked((int)0x80070070));

        Assert.NotNull(exception);
        Assert.True(FileSystemHelper.IsDiskFullError(exception));
    }

    [Theory]
    [InlineData("There is not enough space on the disk.")]
    [InlineData("Disk full")]
    [InlineData("ERROR_DISK_FULL")]
    public void IsDiskFullErrorReturnsTrueForKnownMessages(string message)
    {
        Assert.True(FileSystemHelper.IsDiskFullError(new IOException(message)));
    }

    [Fact]
    public void IsDiskFullErrorReturnsFalseForOtherErrors()
    {
        Assert.False(FileSystemHelper.IsDiskFullError(new IOException("Access denied")));
    }

    [Fact]
    public void IsDiskFullErrorThrowsForNull()
    {
        Assert.Throws<ArgumentNullException>(() => FileSystemHelper.IsDiskFullError(null!));
    }

    [Theory]
    [InlineData(unchecked((int)0x8007016A))] // ERROR_CLOUD_FILE_PROVIDER_NOT_RUNNING
    [InlineData(unchecked((int)0x80070194))] // ERROR_CLOUD_FILE_PROVIDER_TERMINATED
    [InlineData(unchecked((int)0x8007018B))] // ERROR_CLOUD_FILE_ACCESS_DENIED
    [InlineData(unchecked((int)0x8007020B))] // ERROR_CLOUD_FILE_HYDRATION_NOT_AVAILABLE
    public void IsCloudFileErrorReturnsTrueForCloudFileHResults(int hresult)
    {
        Assert.True(FileSystemHelper.IsCloudFileError(
            Marshal.GetExceptionForHR(hresult)!));
    }

    [Theory]
    [InlineData("The cloud file provider is not running.")]
    [InlineData("The cloud operation is not supported.")]
    [InlineData("A cloud provider error occurred.")]
    public void IsCloudFileErrorReturnsTrueForKnownMessages(string message)
    {
        Assert.True(FileSystemHelper.IsCloudFileError(new IOException(message)));
    }

    [Fact]
    public void IsCloudFileErrorDetectsInnerException()
    {
        var exception = new IOException("Read failed",
            Marshal.GetExceptionForHR(unchecked((int)0x8007016A)));

        Assert.True(FileSystemHelper.IsCloudFileError(exception));
    }

    [Theory]
    [InlineData(unchecked((int)0x80070005))] // ACCESS_DENIED is not a cloud-file error
    [InlineData(unchecked((int)0x80070070))] // DISK_FULL is not a cloud-file error
    public void IsCloudFileErrorReturnsFalseForOtherHResults(int hresult)
    {
        Assert.False(FileSystemHelper.IsCloudFileError(Marshal.GetExceptionForHR(hresult)!));
    }

    [Fact]
    public void IsCloudFileErrorReturnsFalseForOtherErrors()
    {
        Assert.False(FileSystemHelper.IsCloudFileError(new IOException("The file is corrupted.")));
    }

    [Fact]
    public void IsCloudFileErrorThrowsForNull()
    {
        Assert.Throws<ArgumentNullException>(() => FileSystemHelper.IsCloudFileError(null!));
    }

    [Fact]
    public void IsPermissionErrorReturnsTrueForUnauthorizedAccessException()
    {
        Assert.True(FileSystemHelper.IsPermissionError(
            new UnauthorizedAccessException("Access to the path '/tmp/test' is denied.")));
    }

    [Theory]
    [InlineData("Operation not permitted")]
    [InlineData("Permission denied")]
    [InlineData("Access is denied.")]
    public void IsPermissionErrorReturnsTrueForKnownMessages(string message)
    {
        Assert.True(FileSystemHelper.IsPermissionError(new IOException(message)));
    }

    [Fact]
    public void IsPermissionErrorReturnsTrueForAccessDeniedHResult()
    {
        Assert.True(FileSystemHelper.IsPermissionError(
            Marshal.GetExceptionForHR(unchecked((int)0x80070005))!));
    }

    [Fact]
    public void IsPermissionErrorDetectsWin32AccessDenied()
    {
        var exception = new IOException("Folder creation failed", new Win32Exception(5));

        Assert.True(FileSystemHelper.IsPermissionError(exception));
    }

    [Fact]
    public void IsPermissionErrorReturnsFalseForOtherErrors()
    {
        Assert.False(FileSystemHelper.IsPermissionError(new IOException("The file is corrupted.")));
    }

    [Fact]
    public void IsPermissionErrorThrowsForNull()
    {
        Assert.Throws<ArgumentNullException>(() => FileSystemHelper.IsPermissionError(null!));
    }

    [Fact]
    public void IsUserEnvironmentErrorReturnsTrueForCloudFileErrors()
    {
        Assert.True(FileSystemHelper.IsUserEnvironmentError(
            new IOException("The cloud file provider is not running.")));
    }

    [Fact]
    public void IsUserEnvironmentErrorReturnsTrueForPermissionErrors()
    {
        Assert.True(FileSystemHelper.IsUserEnvironmentError(new UnauthorizedAccessException()));
    }

    [Fact]
    public void IsUserEnvironmentErrorReturnsFalseForOtherErrors()
    {
        Assert.False(FileSystemHelper.IsUserEnvironmentError(new InvalidOperationException("Unexpected state")));
    }

    [Fact]
    public void IsUserEnvironmentErrorThrowsForNull()
    {
        Assert.Throws<ArgumentNullException>(() => FileSystemHelper.IsUserEnvironmentError(null!));
    }
}

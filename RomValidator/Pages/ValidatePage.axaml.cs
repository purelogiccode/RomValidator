using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Serialization;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RomValidator.Models.NoIntro;
using RomValidator.Services;
using RomValidator.Views;

namespace RomValidator.Pages;

/// <summary>
/// Page that validates ROM files in a folder against a No-Intro DAT file.
/// Supports moving, renaming, and deleting files based on the validation result.
/// </summary>
public partial class ValidatePage : UserControl, IDisposable
{
    private readonly MainWindow _mainWindow;
    private Dictionary<string, List<Rom>> _romDatabase = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, Rom> _romDatabaseBySha1 = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, Rom> _romDatabaseByMd5 = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, Rom> _romDatabaseByCrc = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, Rom> _romDatabaseBySha256 = new(StringComparer.OrdinalIgnoreCase);
    private string _loadedDatFilePath = string.Empty;
    private DateTime _loadedDatFileTimestamp;
    private CancellationTokenSource? _cts;
    private readonly Lock _ctsLock = new();
    private bool _diskSpaceExhausted;

    // Statistics
    private int _totalFilesToProcess;
    private int _successCount;
    private int _failCount;
    private int _unknownCount;
    private int _renamedCount;
    private int _deletedCount;
    private int _duplicateCount;
    private readonly Stopwatch _operationTimer = new();

    /// <summary>Initializes a new instance for the XAML designer.</summary>
    public ValidatePage()
    {
        _mainWindow = null!;
        InitializeComponent();
    }

    /// <summary>
    /// Initializes a new instance of the ValidatePage class.
    /// </summary>
    /// <param name="mainWindow">The main window instance for status updates.</param>
    public ValidatePage(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        try
        {
            InitializeComponent();

            BrowseRomsFolderButton.Click += async (_, _) => await BrowseRomsFolderAsync();
            BrowseDatFileButton.Click += async (_, _) => await BrowseDatFileAsync();
            StartValidationButton.Click += async (_, _) => await StartValidationAsync();
            DownloadDatFilesButton.Click += async (_, _) => await DownloadDatFilesAsync();
            CancelButton.Click += (_, _) => CancelValidation();

            SetupCheckboxHandlers();
            DisplayInstructions();
            ClearDatInfoDisplay();
            _mainWindow.UpdateStatusBarMessage("Ready.");
        }
        catch (Exception ex)
        {
            LoggerService.LogException("ValidatePage", ex, "Error initializing ValidatePage");
        }
    }

    private void SetupCheckboxHandlers()
    {
        // Make Delete and Move mutually exclusive for safety
        DeleteFailedCheckBox.IsCheckedChanged += (_, _) =>
        {
            if (DeleteFailedCheckBox.IsChecked == true)
            {
                MoveFailedCheckBox.IsChecked = false;
            }
        };

        MoveFailedCheckBox.IsCheckedChanged += (_, _) =>
        {
            if (MoveFailedCheckBox.IsChecked == true)
            {
                DeleteFailedCheckBox.IsChecked = false;
            }
        };
    }

    private void DisplayInstructions()
    {
        LogMessage("Welcome to the ROM Validator.");
        LogMessage(
            "This tool validates your ROM files against NoIntro DAT file to ensure they are accurate and uncorrupted.");
        LogMessage("");
        LogMessage("Please follow these steps:");
        LogMessage("1. Select the folder containing the ROM files you want to scan.");
        LogMessage("2. Select the corresponding .dat file.");
        LogMessage("3. Choose your file moving preferences using the checkboxes.");
        LogMessage("4. Click 'Start Validation'.");
        LogMessage("");
        LogMessage("--- Ready for validation ---");
    }

    private async Task StartValidationAsync()
    {
        CancellationTokenSource? operationCts = null; // Capture variable for this operation
        var validationRan = false;
        try
        {
            var romsFolderPath = RomsFolderTextBox.Text;
            var datFilePath = DatFileTextBox.Text;
            var moveSuccess = MoveSuccessCheckBox.IsChecked == true;
            var moveFailed = MoveFailedCheckBox.IsChecked == true;
            var deleteFailed = DeleteFailedCheckBox.IsChecked == true;
            var renameMatched = RenameMatchedFilesCheckBox.IsChecked == true;

            if (string.IsNullOrEmpty(romsFolderPath) || string.IsNullOrEmpty(datFilePath))
            {
                await ShowErrorAsync("Please select both a ROMs folder and a DAT file.");
                if (operationCts != null)
                    await _mainWindow.UpdateStatusBarMessageAsync("Error: Please select paths.", operationCts.Token);
                return;
            }

            if (!Directory.Exists(romsFolderPath))
            {
                await ShowErrorAsync($"The selected ROMs folder does not exist: {romsFolderPath}");
                if (operationCts != null)
                    await _mainWindow.UpdateStatusBarMessageAsync("Error: ROMs folder not found.", operationCts.Token);
                return;
            }

            if (!File.Exists(datFilePath))
            {
                await ShowErrorAsync($"The selected DAT file does not exist: {datFilePath}");
                if (operationCts != null)
                    await _mainWindow.UpdateStatusBarMessageAsync("Error: DAT file not found.", operationCts.Token);
                return;
            }

            // Confirmation dialog for permanent deletion
            if (deleteFailed)
            {
                var confirmationResult = await DialogService.ShowAsync(
                    _mainWindow,
                    "WARNING: You have selected to PERMANENTLY DELETE failed/unknown files.\n\n" +
                    "This action CANNOT be undone. Files will be permanently removed from your disk.\n\n" +
                    $"Source folder: {romsFolderPath}\n\n" +
                    "Are you absolutely sure you want to continue?",
                    "Confirm Permanent Deletion",
                    DialogButtons.YesNo,
                    DialogIcon.Warning);

                if (confirmationResult != DialogResult.Yes)
                {
                    if (operationCts != null)
                        await _mainWindow.UpdateStatusBarMessageAsync("Validation cancelled - deletion not confirmed.",
                            operationCts.Token);
                    return;
                }
            }

            // Cancel previous operation and create new CancellationTokenSource
            lock (_ctsLock)
            {
                _cts?.Cancel(); // Signal cancellation to any running operation
                _cts = new CancellationTokenSource();
                operationCts = _cts; // Capture the instance for this operation
            }

            _diskSpaceExhausted = false;
            ResetOperationStats();
            SetControlsState(false);
            _operationTimer.Restart();

            LogViewer.Clear();
            LogMessage("--- Starting Validation Process ---");
            await _mainWindow.UpdateStatusBarMessageAsync("Validation started...", operationCts.Token);

            // Use the captured CTS instance
            // Skip re-loading if the same DAT file was already loaded and hasn't changed (Issue 8 fix)
            var datFileInfo = new FileInfo(datFilePath);
            bool datLoaded;
            if (string.Equals(_loadedDatFilePath, datFilePath, StringComparison.OrdinalIgnoreCase) &&
                _loadedDatFileTimestamp == datFileInfo.LastWriteTimeUtc &&
                _romDatabase.Count > 0)
            {
                LogMessage("DAT file already loaded, skipping reload.");
                datLoaded = true;
            }
            else
            {
                // LoadDatFileAsync caches the loaded file itself on success.
                datLoaded = await LoadDatFileAsync(datFilePath);
            }

            if (!datLoaded)
            {
                await ShowErrorAsync("Failed to load or parse the DAT file. Please check the log for details.");
                await _mainWindow.UpdateStatusBarMessageAsync("DAT file load failed.", operationCts.Token);
                return;
            }

            await _mainWindow.UpdateStatusBarMessageAsync("DAT file loaded. Starting ROM validation...",
                operationCts.Token);
            validationRan = await PerformValidationAsync(romsFolderPath, moveSuccess, moveFailed, deleteFailed,
                renameMatched, operationCts.Token);
        }
        catch (OperationCanceledException)
        {
            LogMessage("Validation operation was canceled by the user.");
            if (operationCts != null)
                await _mainWindow.UpdateStatusBarMessageAsync("Validation canceled.", operationCts.Token);
        }
        catch (Exception ex) when (FileSystemHelper.IsUserEnvironmentError(ex))
        {
            // Cloud-only files and permission problems are environment conditions,
            // not application bugs: inform the user without sending a bug report.
            LogMessage($"Access to the selected files or folders was denied: {ex.Message}");
            await ShowErrorAsync(
                "ROM Validator could not access the selected files or folders.\n\n" +
                $"Details: {ex.Message}\n\n" +
                "Check that the application is allowed to read and write the ROMs folder and the DAT file, then try again.\n\n" +
                "On macOS, allow ROM Validator under System Settings > Privacy & Security, and run the app from the Applications folder instead of the mounted disk image.");
            if (operationCts != null)
                await _mainWindow.UpdateStatusBarMessageAsync("Validation stopped: file access denied.",
                    operationCts.Token);
        }
        catch (Exception ex)
        {
            LogMessage($"An unexpected error occurred: {ex.Message}");
            await ShowErrorAsync($"An unexpected error occurred during validation: {ex.Message}");
            if (operationCts != null)
                await _mainWindow.UpdateStatusBarMessageAsync("Validation failed with an error.", operationCts.Token);
            _ = _mainWindow.BugReportService.SendBugReportAsync("Exception during PerformValidationAsync", ex);
        }
        finally
        {
            _operationTimer.Stop();
            UpdateProcessingTimeDisplay();
            SetControlsState(true);
            if (validationRan)
            {
                await LogOperationSummaryAsync();
            }

            // Dispose only this operation's CTS instance
            lock (_ctsLock)
            {
                // Only clear field if it's still pointing to our instance
                if (_cts == operationCts)
                {
                    _cts = null;
                }
            }

            operationCts?.Dispose();
        }
    }

    /// <summary>
    /// Validates the files in the selected folder and optionally moves, renames or
    /// deletes them based on the validation result.
    /// </summary>
    /// <param name="romsFolderPath">The folder containing the ROM files.</param>
    /// <param name="moveSuccess">Whether successful files are moved to <c>_success</c>.</param>
    /// <param name="moveFailed">Whether failed/unknown files are moved to <c>_fail</c>.</param>
    /// <param name="deleteFailed">Whether failed/unknown files are permanently deleted.</param>
    /// <param name="renameMatched">Whether files are renamed when their hash matches.</param>
    /// <param name="token">Cancellation token for the operation.</param>
    /// <returns>True when the validation loop actually ran; false when it stopped early.</returns>
    private async Task<bool> PerformValidationAsync(string romsFolderPath, bool moveSuccess, bool moveFailed,
        bool deleteFailed, bool renameMatched, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();

            var successPath = Path.Combine(romsFolderPath, "_success");
            var failPath = Path.Combine(romsFolderPath, "_fail");
            var duplicatePath = Path.Combine(romsFolderPath, "_duplicate");
            if (moveSuccess && !await TryCreateDirectoryAsync(successPath, token)) return false;
            if (moveFailed && !await TryCreateDirectoryAsync(failPath, token)) return false;

            await LogMessageAsync($"Move successful files: {moveSuccess}" +
                                  (moveSuccess ? $" (to {successPath})" : ""));
            await LogMessageAsync($"Move failed/unknown files: {moveFailed}" + (moveFailed ? $" (to {failPath})" : ""));
            await LogMessageAsync($"Delete failed/unknown files: {deleteFailed}" +
                                  (deleteFailed ? " (⚠️ PERMANENT - files will be deleted!)" : ""));
            await LogMessageAsync($"Rename files on hash match: {renameMatched}");

            var enumerationOptions = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = false,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
            };
            var filesToScan =
                await Task.Run(() => Directory.EnumerateFiles(romsFolderPath, "*", enumerationOptions).ToArray(),
                    token);
            _totalFilesToProcess = filesToScan.Length;
            await Dispatcher.UIThread.InvokeAsync(() => ProgressBar.Maximum = _totalFilesToProcess);
            UpdateStatsDisplay();
            await LogMessageAsync($"Found {_totalFilesToProcess} files to validate.");
            await _mainWindow.UpdateStatusBarMessageAsync($"Found {_totalFilesToProcess} files. Starting validation...",
                token);

            if (_totalFilesToProcess == 0)
            {
                await _mainWindow.UpdateStatusBarMessageAsync("No files found to validate.", token);
                return false;
            }

            var filesActuallyProcessedCount = 0;

            // Sequential Processing is intentional to prevent race conditions on file moves.
            // Parallel processing could cause conflicts when multiple threads attempt to move
            // files to the same _success/_fail directories simultaneously.
            foreach (var filePath in filesToScan)
            {
                // Check cancellation at the start of each file
                if (token.IsCancellationRequested) break;

                if (_diskSpaceExhausted)
                {
                    LogMessage(
                        "[WARNING] Validation queue stopped due to insufficient disk space on all available drives.");
                    await _mainWindow.UpdateStatusBarMessageAsync("Validation stopped: insufficient disk space.",
                        token);
                    break;
                }

                await ProcessFileAsync(filePath, successPath, failPath, duplicatePath, moveSuccess, moveFailed,
                    deleteFailed, renameMatched, token);

                var processedSoFar = Interlocked.Increment(ref filesActuallyProcessedCount);
                UpdateProgressDisplay(processedSoFar, _totalFilesToProcess, Path.GetFileName(filePath));
                UpdateStatsDisplay();
                UpdateProcessingTimeDisplay();

                // Force UI to refresh after each file for real-time log display
                await FlushUiUpdatesAsync();
            }

            await _mainWindow.UpdateStatusBarMessageAsync("Validation complete.", token);
            return !token.IsCancellationRequested;
        }
        finally
        {
            // Ensure any leftover temp directories are cleaned up after the queue finishes
            await TempDirectoryHelper.CleanupAllTrackedDirectoriesAsync();
        }
    }

    /// <summary>
    /// Creates an output folder used for moving validated files. When the folder
    /// cannot be created (for example because the app lacks permission to write to
    /// the selected location), the failure is reported to the user as an
    /// environment problem and no bug report is sent.
    /// </summary>
    /// <param name="path">The folder to create.</param>
    /// <param name="token">Cancellation token for the operation.</param>
    /// <returns>True when the folder exists or was created; otherwise false.</returns>
    private async Task<bool> TryCreateDirectoryAsync(string path, CancellationToken token)
    {
        try
        {
            Directory.CreateDirectory(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LoggerService.LogInfo("ValidatePage",
                $"Could not create output folder '{path}': {ex.Message}");
            LogMessage($"[ERROR] Could not create folder '{path}': {ex.Message}");
            await _mainWindow.UpdateStatusBarMessageAsync(
                "Validation stopped: cannot write to the selected folder.", token);
            await DialogService.ShowAsync(
                _mainWindow,
                "ROM Validator could not create an output folder.\n\n" +
                $"Folder: {path}\n" +
                $"Error: {ex.Message}\n\n" +
                "The selected folder may be read-only, or the application may not have permission to write to it.\n\n" +
                "On macOS, allow ROM Validator under System Settings > Privacy & Security, and run the app from the Applications folder instead of the mounted disk image.\n\n" +
                "Validation was stopped.",
                "Cannot Write To Folder",
                DialogButtons.Ok,
                DialogIcon.Warning);
            return false;
        }
    }

    private async Task ProcessFileAsync(string filePath, string successPath, string failPath, string duplicatePath,
        bool moveSuccess, bool moveFailed, bool deleteFailed, bool renameMatched, CancellationToken token)
    {
        var fileName = Path.GetFileName(filePath);
        token.ThrowIfCancellationRequested();

        var fileNameMatch = _romDatabase.TryGetValue(fileName, out var expectedRoms);
        var hashesAlreadyVerified = false;
        string? verifiedMatchDetails = null;

        // If filename doesn't match, try hash-based lookup
        if (!fileNameMatch && renameMatched)
        {
            var fileInfo = new FileInfo(filePath);

            if (!fileInfo.Exists)
            {
                Interlocked.Increment(ref _failCount);
                LogMessage($"[ERROR] {fileName} - File not found during validation (may have been deleted or moved).");
                return;
            }

            // Compute hashes to find a match
            var (hashMatchedRom, matchedHash) = await FindRomByHashAsync(filePath, token);

            if (hashMatchedRom != null)
            {
                // Found a match by hash! Determine new file path
                var directory = Path.GetDirectoryName(filePath);
                if (string.IsNullOrEmpty(directory))
                {
                    Interlocked.Increment(ref _failCount);
                    LogMessage($"[FAILED] {fileName} - Could not determine directory for rename operation.");
                    return;
                }

                // Sanitize the ROM name to prevent path traversal attacks
                var sanitizedRomName = Path.GetFileName(hashMatchedRom.Name);
                if (string.IsNullOrEmpty(sanitizedRomName))
                {
                    Interlocked.Increment(ref _failCount);
                    LogMessage($"[FAILED] {fileName} - Invalid ROM name in DAT file.");
                    return;
                }

                string newFilePath;
                string displayName;

                // Check if this is an archive file - preserve archive extension
                if (HashCalculator.IsArchiveFile(fileName))
                {
                    var originalExtension = Path.GetExtension(fileName);
                    var romNameWithoutExt = Path.GetFileNameWithoutExtension(sanitizedRomName);
                    newFilePath = Path.Combine(directory, romNameWithoutExt + originalExtension);
                    displayName = romNameWithoutExt + originalExtension;
                }
                else
                {
                    newFilePath = Path.Combine(directory, sanitizedRomName);
                    displayName = sanitizedRomName;
                }

                // Check if the file already has the correct filename - no need to rename
                if (string.Equals(fileName, displayName, StringComparison.OrdinalIgnoreCase))
                {
                    // Filename is already correct, just treat it as a match without renaming
                    expectedRoms = [hashMatchedRom];
                    fileNameMatch = true;
                    hashesAlreadyVerified = true;
                    verifiedMatchDetails = $"{matchedHash}: {GetHashValueByType(hashMatchedRom, matchedHash)}";
                    // Continue to hash validation below (file will be processed as a success without rename)
                }
                else
                {
                    // Filename differs, proceed with rename
                    try
                    {
                        await RenameFileAsync(filePath, newFilePath);

                        // If this is an archive, also rename the file inside to match the DAT entry.
                        // RAR archives are converted to ZIP, so track the final path that exists on disk.
                        if (HashCalculator.IsArchiveFile(fileName))
                        {
                            try
                            {
                                newFilePath = await RenameFileInsideArchiveAsync(newFilePath, hashMatchedRom);
                                displayName = Path.GetFileName(newFilePath);
                            }
                            catch (Exception archiveEx)
                            {
                                // Log the error but don't fail the entire rename operation
                                // The file was already renamed successfully, only the internal archive rename failed
                                LogMessage(
                                    $"[WARNING] {fileName} -> {displayName} renamed, but failed to rename content inside archive: {archiveEx.Message}");
                                if (FileSystemHelper.IsDiskFullError(archiveEx))
                                {
                                    _ = _mainWindow.BugReportService.SendBugReportAsync(
                                        $"Error renaming file inside archive '{newFilePath}' to '{hashMatchedRom.Name}'",
                                        archiveEx, null, token);
                                }
                            }
                        }

                        Interlocked.Increment(ref _renamedCount);
                        LogMessage($"[RENAMED] {fileName} -> {displayName} (matched by {matchedHash})");

                        // Update variables to process renamed file
                        filePath = newFilePath;
                        fileName = Path.GetFileName(newFilePath);
                        expectedRoms = [hashMatchedRom];
                        fileNameMatch = true;
                        hashesAlreadyVerified = true; // Hashes were just verified by FindRomByHashAsync (Issue 7 fix)
                        verifiedMatchDetails = $"{matchedHash}: {GetHashValueByType(hashMatchedRom, matchedHash)}";
                    }
                    catch (Exception ex) when
                        (ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
                    {
                        // Destination file already exists. Since we already verified the hash matches,
                        // the existing file is presumably the correct one. The source file is a duplicate.
                        LogMessage(
                            $"[DUPLICATE] {fileName} - {matchedHash}: {GetHashValueByType(hashMatchedRom, matchedHash)} (destination {displayName} already exists)");

                        // Move duplicate to the shared _duplicate folder at the scan root
                        Directory.CreateDirectory(duplicatePath);
                        await MoveFileAsync(filePath, Path.Combine(duplicatePath, fileName));

                        Interlocked.Increment(ref _duplicateCount);
                        return;
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref _failCount);
                        LogMessage(
                            $"[FAILED] {fileName} - Hash matched {hashMatchedRom.Name} but rename failed: {ex.Message}");
                        _ = _mainWindow.BugReportService.SendBugReportAsync(
                            $"Error renaming file '{fileName}' to '{hashMatchedRom.Name}'", ex, null, token);

                        if (moveFailed)
                        {
                            await MoveFileAsync(filePath, Path.Combine(failPath, fileName));
                        }
                        else if (deleteFailed)
                        {
                            await DeleteFileAsync(filePath, fileName);
                        }

                        return;
                    }
                } // Close the else block for "filename differs, proceed with rename"
            }
        }

        // If filename matches DAT but it's an archive and rename is enabled, check/fix internal filenames too.
        // RAR archives are converted to ZIP, so update the path/filename to the final archive on disk.
        if (fileNameMatch && expectedRoms is { Count: > 0 } && renameMatched && HashCalculator.IsArchiveFile(fileName))
        {
            var fixedArchivePath = await FixArchiveInternalFilenamesAsync(filePath, expectedRoms, fileName);
            if (!string.Equals(fixedArchivePath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                filePath = fixedArchivePath;
                fileName = Path.GetFileName(fixedArchivePath);
            }
        }

        if (!fileNameMatch || expectedRoms == null || expectedRoms.Count == 0)
        {
            Interlocked.Increment(ref _unknownCount);
            LogMessage($"[UNKNOWN] {fileName} - Not found in DAT file.");
            if (moveFailed)
            {
                await MoveFileAsync(filePath, Path.Combine(failPath, fileName));
            }
            else if (deleteFailed)
            {
                await DeleteFileAsync(filePath, fileName);
            }

            return;
        }

        var fileInfo2 = new FileInfo(filePath);

        if (!fileInfo2.Exists)
        {
            Interlocked.Increment(ref _failCount);
            LogMessage($"[ERROR] {fileName} - File not found during validation (may have been deleted or moved).");
            return;
        }

        // Skip re-hashing if we already verified hashes during FindRomByHashAsync (Issue 7 fix)
        bool hashMatch;
        string matchDetails;
        if (hashesAlreadyVerified && expectedRoms.Count == 1)
        {
            hashMatch = true;
            matchDetails = verifiedMatchDetails ?? "Hash verified during rename matching";
        }
        else
        {
            (hashMatch, matchDetails) = await CheckHashesAsync(filePath, expectedRoms, token);
        }

        if (hashMatch)
        {
            Interlocked.Increment(ref _successCount);
            LogMessage($"[SUCCESS] {fileName} - {matchDetails}");
            if (moveSuccess) await MoveFileAsync(filePath, Path.Combine(successPath, fileName));
        }
        else
        {
            Interlocked.Increment(ref _failCount);
            // Log failure details explicitly to UI
            LogMessage($"[FAILED] {fileName} - {matchDetails}");

            // If it was a critical error (like extraction failure), it will appear in matchDetails
            if (!string.IsNullOrEmpty(matchDetails) &&
                (matchDetails.Contains("Archive extraction failed", StringComparison.Ordinal) ||
                 matchDetails.Contains("Error", StringComparison.Ordinal)))
            {
                // Optional: Highlight critical errors
                await _mainWindow.UpdateStatusBarMessageAsync($"Error processing {fileName}", token);
            }

            if (moveFailed)
            {
                await MoveFileAsync(filePath, Path.Combine(failPath, fileName));
            }
            else if (deleteFailed)
            {
                await DeleteFileAsync(filePath, fileName);
            }
        }
    }

    private static string? GetHashValueByType(Rom rom, string hashType)
    {
        return hashType.ToUpperInvariant() switch
        {
            "SHA256" => rom.Sha256,
            "SHA1" => rom.Sha1,
            "MD5" => rom.Md5,
            "CRC32" => rom.Crc,
            _ => null
        };
    }

    private async Task<(bool IsValid, string Message)> CheckHashesAsync(string filePath, List<Rom> expectedRoms,
        CancellationToken token)
    {
        try
        {
            // Use HashCalculator to properly handle archives - extracts and hashes contents
            var gameFiles = await HashCalculator.CalculateHashesAsync(filePath, token);

            // Check if extraction failed
            if (gameFiles.Count == 1 && !string.IsNullOrEmpty(gameFiles[0].ErrorMessage))
            {
                // Only archives are "extracted"; for a regular file the error already
                // describes the problem (for example a cloud-only placeholder).
                var prefix = HashCalculator.IsArchiveFile(filePath) ? "Archive extraction failed: " : string.Empty;
                return (false, $"{prefix}{gameFiles[0].ErrorMessage}");
            }

            // For archives with multiple files, we validate each file inside
            // For regular files, there's just one entry
            var successDetails = new List<string>();
            var allErrors = new List<string>();

            foreach (var gameFile in gameFiles)
            {
                // Check this file against all potential ROM definitions
                var fileMatched = false;
                var fileErrors = new List<string>();

                foreach (var expectedRom in expectedRoms)
                {
                    var sizeMatch = gameFile.FileSize == expectedRom.Size;

                    // Strict No-Intro validation: ALL hashes present in the DAT must match
                    // Check each hash type - if DAT has it, file must match it
                    var sha256Match = string.IsNullOrEmpty(expectedRom.Sha256) ||
                                      (!string.IsNullOrEmpty(gameFile.Sha256) &&
                                       gameFile.Sha256.Equals(expectedRom.Sha256, StringComparison.OrdinalIgnoreCase));
                    var sha1Match = string.IsNullOrEmpty(expectedRom.Sha1) ||
                                    (!string.IsNullOrEmpty(gameFile.Sha1) && gameFile.Sha1.Equals(expectedRom.Sha1,
                                        StringComparison.OrdinalIgnoreCase));
                    var md5Match = string.IsNullOrEmpty(expectedRom.Md5) ||
                                   (!string.IsNullOrEmpty(gameFile.Md5) && gameFile.Md5.Equals(expectedRom.Md5,
                                       StringComparison.OrdinalIgnoreCase));
                    var crcMatch = string.IsNullOrEmpty(expectedRom.Crc) ||
                                   (!string.IsNullOrEmpty(gameFile.Crc32) && gameFile.Crc32.Equals(expectedRom.Crc,
                                       StringComparison.OrdinalIgnoreCase));

                    // All present hashes must match (strict No-Intro compliance)
                    if (sizeMatch && sha256Match && sha1Match && md5Match && crcMatch)
                    {
                        var details = new List<string>();
                        if (!string.IsNullOrEmpty(expectedRom.Sha256)) details.Add($"SHA256: {gameFile.Sha256}");
                        if (!string.IsNullOrEmpty(expectedRom.Sha1)) details.Add($"SHA1: {gameFile.Sha1}");
                        if (!string.IsNullOrEmpty(expectedRom.Md5)) details.Add($"MD5: {gameFile.Md5}");
                        if (!string.IsNullOrEmpty(expectedRom.Crc)) details.Add($"CRC32: {gameFile.Crc32}");

                        successDetails.Add(
                            $"{gameFile.FileName}: {(details.Count > 0 ? string.Join(", ", details) : "Size matched (no hashes in DAT)")}");
                        fileMatched = true;
                        break;
                    }

                    // Collect error info for this expected ROM
                    var mismatchReason = new List<string>();
                    if (!sizeMatch) mismatchReason.Add($"Size (Exp: {expectedRom.Size}, Got: {gameFile.FileSize})");
                    if (!sha256Match) mismatchReason.Add("SHA256 mismatch");
                    if (!sha1Match) mismatchReason.Add("SHA1 mismatch");
                    if (!md5Match) mismatchReason.Add("MD5 mismatch");
                    if (!crcMatch) mismatchReason.Add("CRC32 mismatch");
                    fileErrors.Add($"[{string.Join(", ", mismatchReason)}]");
                }

                if (!fileMatched)
                {
                    allErrors.Add($"{gameFile.FileName}: {string.Join(" | ", fileErrors)}");
                }
            }

            // Return success if at least one file inside matched
            if (successDetails.Count > 0)
            {
                return (true, string.Join("; ", successDetails));
            }

            return (false, $"No match found among {expectedRoms.Count} DAT entries: {string.Join("; ", allErrors)}");
        }
        catch (OperationCanceledException)
        {
            return (false, "Operation canceled");
        }
        catch (Exception ex) when (FileSystemHelper.IsUserEnvironmentError(ex))
        {
            // Cloud-only files and permission problems are environment conditions,
            // not application bugs: log at Information level so no bug report is sent.
            LoggerService.LogInfo("Validation", $"Could not access file '{filePath}': {ex.Message}");
            return (false, $"File access error: {ex.Message}");
        }
        catch (IOException ex)
        {
            // Corrupted/unreadable files are user-environment issues, not application bugs:
            // log locally at Information level so no bug report is sent.
            LoggerService.LogInfo("Validation", $"IO error reading file '{filePath}': {ex.Message}");
            return (false, $"File I/O error (file may be corrupted or unreadable): {ex.Message}");
        }
        catch (Exception ex)
        {
            // Only report actual application bugs
            _ = _mainWindow.BugReportService.SendBugReportAsync($"Error checking hashes for file '{filePath}'", ex,
                null, token);
            return (false, $"Error during hash check: {ex.Message}");
        }
    }

    private async Task<bool> LoadDatFileAsync(string datFilePath)
    {
        LogMessage($"Loading and parsing DAT file: {Path.GetFileName(datFilePath)}...");
        _mainWindow.UpdateStatusBarMessage($"Loading DAT: {Path.GetFileName(datFilePath)}...");
        ClearDatInfoDisplay();

        var extension = Path.GetExtension(datFilePath).ToLowerInvariant();
        if (!string.Equals(extension, ".dat", StringComparison.OrdinalIgnoreCase) && !string.Equals(extension, ".xml", StringComparison.OrdinalIgnoreCase))
        {
            var errorMsg = "Invalid file type.\n\n" +
                           "ROM Validator requires a No-Intro XML DAT file with a .dat or .xml extension.\n\n" +
                           $"The selected file '{Path.GetFileName(datFilePath)}' is not a recognized DAT file.\n\n" +
                           "Please select a valid No-Intro XML DAT file.";
            LogMessage($"Error: {errorMsg}");
            await ShowIncompatibleDatFileErrorAsync(errorMsg);
            ClearRomDatabase();
            _mainWindow.UpdateStatusBarMessage("Invalid file type. Please select a .dat or .xml file.");
            return false;
        }

        string? datFilePreview = null;

        try
        {
            // Read a preview of the DAT file for error reporting (first 5000 characters).
            // Latin-1 maps bytes 1:1 to chars, so binary magic-number signatures
            // (7z, GZIP, PNG, ...) remain detectable in the preview string.
            try
            {
                await using var stream = new FileStream(datFilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    4096, true);
                using var reader = new StreamReader(stream, Encoding.Latin1);
                var buffer = new char[5000];
                var charsRead = await reader.ReadBlockAsync(buffer, 0, 5000);
                datFilePreview = new string(buffer, 0, charsRead);

                // Only mark the preview truncated when there really is more content:
                // probe with a single extra character (EndOfStream would be CA2024).
                if (charsRead == buffer.Length)
                {
                    var probe = new char[1];
                    if (await reader.ReadBlockAsync(probe, 0, 1) > 0)
                    {
                        datFilePreview += "\n\n[... FILE TRUNCATED FOR PREVIEW ...]";
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerService.LogDebug("ValidatePage", $"Could not read DAT file preview: {ex.Message}");
                datFilePreview = "[Could not read file preview]";
            }

            // Quick check for common incompatible formats - MUST happen before XML parsing

            // 0. Check for an empty file (e.g. a failed/truncated download). This is a
            // user-input/environment issue, not an app bug, so no bug report is sent.
            if (new FileInfo(datFilePath).Length == 0)
            {
                const string errorMsg = "The selected DAT file is empty (0 bytes).\n\n" +
                                        "This usually means the download failed or was interrupted.\n\n" +
                                        "Please re-download a valid No-Intro XML DAT file from https://no-intro.org/";
                LogMessage($"Error: {errorMsg}");

                await ShowIncompatibleDatFileErrorAsync(errorMsg);
                ClearRomDatabase();
                _mainWindow.UpdateStatusBarMessage("DAT file is empty.");
                return false;
            }

            // 1. Check for ZIP format (magic number "PK")
            if (datFilePreview.StartsWith("PK", StringComparison.Ordinal))
            {
                const string errorMsg = "Incompatible file format.\n\n" +
                                        "This application only supports No-Intro XML DAT files.\n\n" +
                                        "The selected file appears to be a ZIP archive. Please unzip it first and load the .dat or .xml file inside.";
                LogMessage($"Error: {errorMsg}");

                // Send sample to developer
                var detailedError =
                    $"User attempted to load a ZIP file as a DAT file: {Path.GetFileName(datFilePath)}\n\n" +
                    $"File Preview:\n{datFilePreview}";
                _ = _mainWindow.BugReportService.SendBugReportAsync(detailedError);

                await ShowIncompatibleDatFileErrorAsync(errorMsg);
                ClearRomDatabase();
                _mainWindow.UpdateStatusBarMessage("ZIP files are not supported.");
                return false;
            }

            // 2. Check for HTML format (likely from GitLab/GitHub UI download error)
            if (datFilePreview.Contains("<!DOCTYPE html>", StringComparison.OrdinalIgnoreCase) ||
                datFilePreview.Contains("<html", StringComparison.OrdinalIgnoreCase))
            {
                const string errorMsg = "Incompatible DAT file format.\n\n" +
                                        "This application only supports No-Intro XML DAT files.\n\n" +
                                        "The selected file appears to be an HTML webpage. This usually happens when downloading from GitHub or GitLab using 'Save Link As' instead of downloading the raw file.";
                LogMessage($"Error: {errorMsg}");

                // Send sample to developer
                var detailedError =
                    $"User attempted to load an HTML file as a DAT file: {Path.GetFileName(datFilePath)}\n\n" +
                    $"File Preview:\n{datFilePreview}";
                _ = _mainWindow.BugReportService.SendBugReportAsync(detailedError);

                await ShowIncompatibleDatFileErrorAsync(errorMsg);
                ClearRomDatabase();
                _mainWindow.UpdateStatusBarMessage("HTML pages are not supported.");
                return false;
            }

            // 2b. Check for known binary file signatures (e.g. a ROM/disc image renamed or
            // mistakenly selected as a DAT). These are user-input mistakes, not app bugs,
            // so we detect them early and do NOT send a bug report.
            var binaryFormat = DetectKnownBinaryFormat(datFilePreview);
            if (binaryFormat != null)
            {
                var errorMsg = "Incompatible file format.\n\n" +
                               "This application only supports No-Intro XML DAT files.\n\n" +
                               $"The selected file appears to be a binary {binaryFormat} file, not a text-based XML DAT file.\n\n" +
                               "Please select a valid No-Intro XML DAT file from https://no-intro.org/";
                LogMessage($"Error: {errorMsg}");

                await ShowIncompatibleDatFileErrorAsync(errorMsg);
                ClearRomDatabase();
                _mainWindow.UpdateStatusBarMessage($"{binaryFormat} files are not supported.");
                return false;
            }

            // 3. Scan the first several lines to detect incompatible formats (ClrMamePro, MAME, etc.)
            var isClrMameProFormat = false;
            var isMameFormat = false;
            using (var sr = new StreamReader(datFilePath, Encoding.UTF8, true, 4096))
            {
                for (var i = 0; i < 20; i++) // Scan more lines for better detection
                {
                    var line = await sr.ReadLineAsync();
                    if (line is null) break;

                    var trimmedLine = line.TrimStart();

                    // Detect ClrMamePro text format
                    if (trimmedLine.Contains("clrmamepro (", StringComparison.OrdinalIgnoreCase) &&
                        !trimmedLine.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
                    {
                        isClrMameProFormat = true;
                        break;
                    }

                    // Detect MAME/ClrMamePro XML format (uses <machine> instead of <game>)
                    if (trimmedLine.Contains("<machine", StringComparison.OrdinalIgnoreCase))
                    {
                        isMameFormat = true;
                        break;
                    }

                    // Stop early if we hit No-Intro specific tags to avoid false positives
                    if (trimmedLine.StartsWith("<game", StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                }
            }

            if (isClrMameProFormat || isMameFormat)
            {
                var formatType = isClrMameProFormat ? "ClrMamePro text" : "MAME/ClrMamePro XML";
                var errorMsg = $"Incompatible DAT file format ({formatType}).\n\n" +
                               "The current version of ROM Validator only supports No-Intro XML DAT files.\n\n" +
                               "Please download a compatible XML format DAT file from https://no-intro.org/";
                LogMessage($"Error: {errorMsg}");

                await ShowIncompatibleDatFileErrorAsync(errorMsg);
                ClearRomDatabase(); // Clear stale data from previous valid DAT (Issue 10 fix)
                _mainWindow.UpdateStatusBarMessage("DAT file format not supported.");
                return false;
            }

            // 4. Check for generic binary or non-XML content (e.g. an emulator's
            // playhistory.dat or other app data mistakenly selected as a DAT).
            // Valid XML must start with '<' after optional BOM/whitespace. Files
            // like playhistory.dat contain mostly ASCII paths with embedded
            // control bytes (e.g. 0x01), so the ratio-based binary heuristic
            // alone is not enough to catch them. These are user-input mistakes,
            // not app bugs, so we handle them here (after the ClrMamePro/MAME
            // checks above, which have their own specific messages) and do NOT
            // send a bug report.
            if (!HasXmlTextBom(datFilePreview) &&
                (LooksLikeBinaryContent(datFilePreview) || !LooksLikeXmlContent(datFilePreview)))
            {
                const string errorMsg = "Incompatible file format.\n\n" +
                                        "This application only supports No-Intro XML DAT files.\n\n" +
                                        "The selected file does not appear to be a text-based XML DAT file (it looks like binary or application data).\n\n" +
                                        "Please select a valid No-Intro XML DAT file from https://no-intro.org/";
                LogMessage($"Error: {errorMsg}");

                await ShowIncompatibleDatFileErrorAsync(errorMsg);
                ClearRomDatabase();
                _mainWindow.UpdateStatusBarMessage("Binary files are not supported.");
                return false;
            }

            // First validation pass - check for <datafile> root element
            try
            {
                await using var validationStream = new FileStream(datFilePath, FileMode.Open, FileAccess.Read,
                    FileShare.Read, 65536, true);
                using var validationReader = XmlReader.Create(validationStream,
                    new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });

                if (!validationReader.ReadToFollowing("datafile"))
                {
                    // The file is valid XML but is not a No-Intro DAT (e.g. a No-Intro
                    // detector file or a ClrMamePro collection/index). This is a
                    // user-input mistake, not an application bug, so no bug report is
                    // sent. Detect common look-alikes to give a more specific hint.
                    string errorMsg;
                    if (datFilePreview.Contains("<detector", StringComparison.OrdinalIgnoreCase))
                    {
                        errorMsg = "Incompatible XML file.\n\n" +
                                   "This application only supports No-Intro XML DAT files.\n\n" +
                                   "The selected file is a No-Intro detector file (<detector>), not a DAT file.\n\n" +
                                   "Please select the matching No-Intro .dat file instead.";
                    }
                    else if (datFilePreview.Contains("<clrmamepro", StringComparison.OrdinalIgnoreCase))
                    {
                        errorMsg = "Incompatible XML file.\n\n" +
                                   "This application only supports No-Intro XML DAT files.\n\n" +
                                   "The selected file is a ClrMamePro collection/index file, not a DAT file.\n\n" +
                                   "Please select a No-Intro XML DAT file from https://no-intro.org/";
                    }
                    else
                    {
                        errorMsg = "Incompatible DAT file format.\n\n" +
                                   "This application only supports No-Intro XML DAT files.\n\n" +
                                   "The selected file does not contain the required <datafile> root element.\n\n" +
                                   "Please ensure you are using a No-Intro XML DAT file from https://no-intro.org/";
                    }

                    LogMessage($"Error: {errorMsg}");

                    await ShowIncompatibleDatFileErrorAsync(errorMsg);
                    ClearRomDatabase(); // Clear stale data from previous valid DAT (Issue 10 fix)
                    _mainWindow.UpdateStatusBarMessage("DAT file format not supported.");
                    return false;
                }
            }
            catch (XmlException xmlEx)
            {
                const string errorMsg = "Incompatible DAT file format.\n\n" +
                                        "This application only supports No-Intro XML DAT files.\n\n" +
                                        "The selected file does not contain valid XML data or is a binary file.\n\n" +
                                        "Please ensure you are using a No-Intro XML DAT file from https://no-intro.org/";
                LogMessage($"Error: {errorMsg}");

                // Only report genuinely malformed XML. Binary files (e.g. disc images renamed
                // to .dat) or non-XML app data (e.g. an emulator's playhistory.dat)
                // are user-input mistakes, not application bugs, so skip the report.
                if (DetectKnownBinaryFormat(datFilePreview) == null && !LooksLikeBinaryContent(datFilePreview) && LooksLikeXmlContent(datFilePreview))
                {
                    var detailedError = $"XML parsing error for DAT file: {Path.GetFileName(datFilePath)}\n\n" +
                                        $"Error: {xmlEx.Message}\n\n" +
                                        $"Line: {xmlEx.LineNumber}, Position: {xmlEx.LinePosition}\n\n" +
                                        $"File Preview:\n{datFilePreview}";
                    _ = _mainWindow.BugReportService.SendBugReportAsync(detailedError, xmlEx);
                }

                await ShowIncompatibleDatFileErrorAsync(errorMsg);
                ClearRomDatabase();
                _mainWindow.UpdateStatusBarMessage("DAT file format not supported.");
                return false;
            }

            // Create serializer with our updated models
            var serializer = new XmlSerializer(typeof(Datafile));

            // Deserialize the DAT file
            await using var deserializeStream =
                new FileStream(datFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            using var xmlReader = XmlReader.Create(deserializeStream,
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });

            var datafile = await Task.Run(() => (Datafile?)serializer.Deserialize(xmlReader));
            if (datafile?.Games is null || datafile.Games.Count == 0)
            {
                const string errorMsg = "Incompatible or empty DAT file.\n\n" +
                                        "This application only supports No-Intro XML DAT files.\n\n" +
                                        "The selected file was parsed but contains no game entries.\n\n" +
                                        "Please ensure you're using a valid No-Intro DAT file from https://no-intro.org/";
                LogMessage($"Error: {errorMsg}");

                // Send sample to developer
                var detailedError =
                    $"User attempted to load empty/invalid DAT file: {Path.GetFileName(datFilePath)}\n\n" +
                    $"File Preview:\n{datFilePreview}";
                _ = _mainWindow.BugReportService.SendBugReportAsync(detailedError);

                await ShowIncompatibleDatFileErrorAsync(errorMsg);
                ClearRomDatabase(); // Clear stale data from previous valid DAT (Issue 10 fix)
                _mainWindow.UpdateStatusBarMessage("Error: DAT file empty or invalid.");
                return false;
            }

            // Build ROM database (only from <rom> elements)
            var allRoms = datafile.Games
                .SelectMany(static g => g.Roms)
                .Where(static r => !string.IsNullOrEmpty(r.Name))
                .ToList();

            _romDatabase = allRoms
                .GroupBy(static r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static g => g.Key, static g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            // Check for filename collisions in the DAT (same filename, different hashes)
            var datCollisions = _romDatabase
                .Where(static kvp =>
                    kvp.Value.Select(static r => r.Sha256).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                .ToList();

            if (datCollisions.Count > 0)
            {
                var collisionMessage = new StringBuilder();
                collisionMessage.AppendLine("WARNING: This DAT file contains filename collisions!");
                collisionMessage.AppendLine("The following ROM filenames appear multiple times with different hashes:");
                collisionMessage.AppendLine();
                foreach (var (romName, roms) in datCollisions)
                {
                    collisionMessage.AppendLine(CultureInfo.InvariantCulture, $"  '{romName}' ({roms.Count} entries):");
                    foreach (var rom in roms)
                    {
                        collisionMessage.AppendLine(CultureInfo.InvariantCulture,
                            $"    - Size: {rom.Size}, SHA256: {rom.Sha256}");
                    }

                    collisionMessage.AppendLine();
                }

                collisionMessage.AppendLine("Validation will attempt to match by hash, but results may be unexpected.");

                LogMessage($"WARNING: DAT file has {datCollisions.Count} filename collision(s)!");
                await DialogService.ShowAsync(_mainWindow, collisionMessage.ToString(),
                    "DAT File Contains Filename Collisions", DialogButtons.Ok, DialogIcon.Warning);
            }

            // Build hash-based lookup dictionaries
            _romDatabaseBySha1 = allRoms
                .Where(static r => !string.IsNullOrEmpty(r.Sha1))
                .GroupBy(static r => r.Sha1, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static g => g.Key, static g => g.First(), StringComparer.OrdinalIgnoreCase);

            _romDatabaseByMd5 = allRoms
                .Where(static r => !string.IsNullOrEmpty(r.Md5))
                .GroupBy(static r => r.Md5, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static g => g.Key, static g => g.First(), StringComparer.OrdinalIgnoreCase);

            _romDatabaseByCrc = allRoms
                .Where(static r => !string.IsNullOrEmpty(r.Crc))
                .GroupBy(static r => r.Crc, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static g => g.Key, static g => g.First(), StringComparer.OrdinalIgnoreCase);

            _romDatabaseBySha256 = allRoms
                .Where(static r => !string.IsNullOrEmpty(r.Sha256))
                .GroupBy(static r => r.Sha256, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static g => g.Key, static g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Validate we actually got ROM entries
            if (_romDatabase.Count == 0)
            {
                const string errorMsg = "Incompatible DAT file structure.\n\n" +
                                        "This application only supports No-Intro XML DAT files.\n\n" +
                                        "The selected file contains game entries but no ROM entries.\n\n" +
                                        "Please ensure you're using a valid No-Intro DAT file from https://no-intro.org/";
                LogMessage($"Error: {errorMsg}");

                // Send sample to developer
                var detailedError =
                    $"User attempted to load DAT file with no ROM entries: {Path.GetFileName(datFilePath)}\n\n" +
                    $"Games found: {datafile.Games.Count}\n" +
                    "ROM entries: 0\n\n" +
                    $"File Preview:\n{datFilePreview}";
                _ = _mainWindow.BugReportService.SendBugReportAsync(detailedError);

                await ShowIncompatibleDatFileErrorAsync(errorMsg);
                ClearRomDatabase(); // Clear stale data from previous valid DAT (Issue 10 fix)
                _mainWindow.UpdateStatusBarMessage("Error: No ROM entries found.");
                return false;
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                DatNameTextBlock.Text = datafile.Header?.Name ?? "N/A";
                DatDescriptionTextBlock.Text = datafile.Header?.Description ?? "N/A";
                DatVersionTextBlock.Text = datafile.Header?.Version ?? "N/A";
                DatAuthorTextBlock.Text = datafile.Header?.Author ?? "N/A";
                DatHomepageTextBlock.Text = datafile.Header?.Homepage ?? "N/A";
                DatUrlTextBlock.Text = datafile.Header?.Url ?? "N/A";
                DatRomCountTextBlock.Text = _romDatabase.Count.ToString(CultureInfo.InvariantCulture);
            });

            LogMessage($"Successfully loaded {_romDatabase.Count} unique ROM entries from '{datafile.Header?.Name}'.");
            _mainWindow.UpdateStatusBarMessage($"DAT loaded: {datafile.Header?.Name} ({_romDatabase.Count} ROMs).");

            // Cache the loaded file so re-running validation with the same unchanged DAT
            // skips re-parsing (Issue 8 fix). Set here so browse-loaded files benefit too.
            _loadedDatFilePath = datFilePath;
            _loadedDatFileTimestamp = new FileInfo(datFilePath).LastWriteTimeUtc;
            return true;
        }
        catch (InvalidOperationException ex) when (ex.InnerException != null)
        {
            // Handle specific XML serialization errors
            var innerMsg = ex.InnerException.Message;

            var errorMsg = "Incompatible DAT file format.\n\n" +
                           "This application only supports No-Intro XML DAT files.\n\n" +
                           $"XML Parsing Error: {innerMsg}\n\n" +
                           "Common causes:\n" +
                           "• The file is in ClrMamePro text format (not XML)\n" +
                           "• The XML structure is invalid or corrupted\n\n" +
                           "Please download a compatible No-Intro XML DAT file from https://no-intro.org/";

            LogMessage($"Error: {errorMsg}");

            // Only report XML that at least looks like a DAT. Binary or non-XML
            // app data mistakenly selected as a DAT is a user-input mistake,
            // not an application bug (see early guards above).
            var detailedError = $"XML Serialization error for DAT file: {Path.GetFileName(datFilePath)}\n\n" +
                                $"Error: {innerMsg}\n\n" +
                                $"Full Exception: {ex}\n\n" +
                                $"File Preview:\n{datFilePreview}";
            if (DetectKnownBinaryFormat(datFilePreview) == null && !LooksLikeBinaryContent(datFilePreview) && LooksLikeXmlContent(datFilePreview))
            {
                _ = _mainWindow.BugReportService.SendBugReportAsync(detailedError, ex);
            }

            await ShowIncompatibleDatFileErrorAsync(errorMsg);
            ClearRomDatabase(); // Clear stale data from previous valid DAT (Issue 10 fix)
            ClearDatInfoDisplay();
            _mainWindow.UpdateStatusBarMessage("Error: Failed to parse DAT file.");
            return false;
        }
        catch (XmlException xmlEx)
        {
            var errorMsg = "Incompatible DAT file format.\n\n" +
                           "This application only supports No-Intro XML DAT files.\n\n" +
                           $"XML Error: {xmlEx.Message}\n\n" +
                           "The file does not appear to be valid XML or is corrupted.\n\n" +
                           "Please download a compatible No-Intro XML DAT file from https://no-intro.org/";

            LogMessage($"Error: {errorMsg}");

            // Send sample to developer
            var detailedError = $"XML parsing error for DAT file: {Path.GetFileName(datFilePath)}\n\n" +
                                $"Error: {xmlEx.Message}\n\n" +
                                $"Line: {xmlEx.LineNumber}, Position: {xmlEx.LinePosition}\n\n" +
                                $"File Preview:\n{datFilePreview}";

            // Only report genuinely malformed XML. Binary files (e.g. disc images renamed
            // to .dat) or non-XML app data (e.g. an emulator's playhistory.dat)
            // are user-input mistakes, not application bugs, so skip the report.
            if (DetectKnownBinaryFormat(datFilePreview) == null && !LooksLikeBinaryContent(datFilePreview) && LooksLikeXmlContent(datFilePreview))
            {
                _ = _mainWindow.BugReportService.SendBugReportAsync(detailedError, xmlEx);
            }

            await ShowIncompatibleDatFileErrorAsync(errorMsg);
            ClearRomDatabase(); // Clear stale data from previous valid DAT (Issue 10 fix)
            ClearDatInfoDisplay();
            _mainWindow.UpdateStatusBarMessage("Error: Invalid XML format.");
            return false;
        }
        catch (Exception ex)
        {
            var errorMsg = "Unexpected error loading DAT file.\n\n" +
                           $"Error: {ex.Message}\n\n" +
                           "This application only supports No-Intro XML DAT files.\n\n" +
                           "Please ensure you're using a valid No-Intro DAT file from https://no-intro.org/\n\n" +
                           "If the problem persists, the file may be corrupted.";

            LogMessage($"Error: {errorMsg}");

            // Send sample to developer
            var detailedError = $"Unexpected error loading DAT file: {Path.GetFileName(datFilePath)}\n\n" +
                                $"Error: {ex.Message}\n\n" +
                                $"Exception Type: {ex.GetType().Name}\n\n" +
                                $"File Preview:\n{datFilePreview}";
            _ = _mainWindow.BugReportService.SendBugReportAsync(detailedError, ex);

            await ShowErrorAsync(errorMsg);
            ClearRomDatabase(); // Clear stale data from previous valid DAT (Issue 10 fix)
            ClearDatInfoDisplay();
            _mainWindow.UpdateStatusBarMessage("Error: Failed to load DAT file.");
            return false;
        }
    }

    private Task ShowIncompatibleDatFileErrorAsync(string message)
    {
        return DialogService.ShowAsync(_mainWindow, message, "Incompatible DAT File Format",
            DialogButtons.Ok, DialogIcon.Warning);
    }

    /// <summary>
    /// Detects whether the given file preview matches a known binary file signature
    /// (e.g. a disc/ROM image mistakenly selected as a DAT file). Returns a friendly
    /// format name if recognized, otherwise null.
    /// </summary>
    private static string? DetectKnownBinaryFormat(string? preview)
    {
        if (string.IsNullOrEmpty(preview)) return null;

        // MAME CHD compressed hunks of data - header starts with "MComprHD"
        if (preview.StartsWith("MComprHD", StringComparison.Ordinal)) return "CHD disc image";

        // RIFF containers (e.g. some WAV/AVI/webp) and common ROM/disc signatures
        if (preview.StartsWith("RIFF", StringComparison.Ordinal)) return "RIFF binary";
        if (preview.StartsWith("7z\u00BC\u00AF'\u001C", StringComparison.Ordinal)) return "7-Zip archive";
        if (preview.StartsWith("Rar!", StringComparison.Ordinal)) return "RAR archive";
        if (preview.StartsWith("\u001F\u008B", StringComparison.Ordinal)) return "GZIP archive";
        if (preview.StartsWith("BZh", StringComparison.Ordinal) && preview.Length > 3 && preview[3] >= '1' &&
            preview[3] <= '9') return "BZip2 archive";
        if (preview.StartsWith("\u00FD7zXZ", StringComparison.Ordinal)) return "XZ archive";
        if (preview.StartsWith("(\u00B5/\u00FD", StringComparison.Ordinal)) return "Zstandard archive";
        if (preview.StartsWith("\u0089PNG", StringComparison.Ordinal)) return "PNG image";
        if (preview.StartsWith("%PDF", StringComparison.Ordinal)) return "PDF document";
        if (preview.StartsWith("NES\u001A", StringComparison.Ordinal)) return "NES ROM";

        return null;
    }

    /// <summary>
    /// Heuristically determines whether the file preview is binary rather than text,
    /// by checking for a high proportion of NUL / non-printable control characters
    /// and non-ASCII bytes. Compressed/binary DAT files (e.g. RetroAchievements.dat)
    /// contain many bytes >= 0x80 that are not control characters, so both are counted.
    /// Used to avoid reporting binary files as XML parsing bugs.
    /// </summary>
    private static bool LooksLikeBinaryContent(string? preview)
    {
        if (string.IsNullOrEmpty(preview)) return false;

        var sampleLength = Math.Min(preview.Length, 512);
        if (sampleLength == 0) return false;

        var controlCount = 0;
        for (var i = 0; i < sampleLength; i++)
        {
            var c = preview[i];
            // Characters forbidden in XML 1.0 text (except \t, \n, \r) never appear
            // in valid XML DAT files. Files like an emulator's playhistory.dat embed
            // bytes such as 0x01 among mostly-ASCII paths, so a pure ratio check
            // misses them. Treat any such byte as an immediate binary signal.
            if (c == '\0' || (c < '\u0020' && c != '\r' && c != '\n' && c != '\t') || c == '\u007F')
            {
                return true;
            }

            // Count non-whitespace control characters
            if (char.IsControl(c) && c != '\r' && c != '\n' && c != '\t')
            {
                controlCount++;
                continue;
            }

            // Count non-ASCII bytes (No-Intro XML DATs are overwhelmingly ASCII;
            // the rare UTF-8 accented characters stay far below this threshold)
            if (c > '\u007E')
            {
                controlCount++;
            }
        }

        return controlCount > sampleLength / 10;
    }

    /// <summary>
    /// Determines whether the file preview looks like XML text at all. Valid XML
    /// must start with '&lt;' after an optional BOM and whitespace (e.g. "&lt;?xml",
    /// "&lt;datafile", "&lt;!--"). Anything else (e.g. an emulator's playhistory.dat)
    /// cannot be a valid DAT file, so it is a user-input mistake rather than an
    /// application bug and must not trigger a bug report.
    /// </summary>
    private static bool LooksLikeXmlContent(string? preview)
    {
        if (string.IsNullOrWhiteSpace(preview)) return false;

        var trimmed = preview.TrimStart();

        // Strip a BOM, whether decoded as UTF-16 or as Latin-1 bytes (EF BB BF).
        trimmed = trimmed.TrimStart('\uFEFF');
        if (trimmed.StartsWith("ï»¿", StringComparison.Ordinal))
        {
            trimmed = trimmed[3..].TrimStart();
            trimmed = trimmed.TrimStart('\uFEFF');
        }

        return trimmed.StartsWith('<');
    }

    /// <summary>
    /// Determines whether the preview starts with a UTF-16 or UTF-32 byte order mark.
    /// Valid XML may be encoded as UTF-16/UTF-32; because the preview is decoded as
    /// Latin-1 those files look binary, so the BOM must be trusted and the content
    /// validated by the XML reader instead of the binary heuristics.
    /// </summary>
    /// <param name="preview">The raw DAT file preview.</param>
    /// <returns>True when the preview starts with a UTF-16/UTF-32 BOM.</returns>
    private static bool HasXmlTextBom(string? preview)
    {
        if (string.IsNullOrEmpty(preview))
        {
            return false;
        }

        // Latin-1 decoding of the BOM bytes: FF FE (UTF-16 LE), FE FF (UTF-16 BE),
        // FF FE 00 00 (UTF-32 LE), 00 00 FE FF (UTF-32 BE).
        return preview.StartsWith("\u00FF\u00FE", StringComparison.Ordinal) ||
               preview.StartsWith("\u00FE\u00FF", StringComparison.Ordinal) ||
               preview.StartsWith("\0\0\u00FE\u00FF", StringComparison.Ordinal);
    }

    private async Task<(Rom? Rom, string HashType)> FindRomByHashAsync(string filePath, CancellationToken token)
    {
        try
        {
            // Use HashCalculator to properly handle archives - extracts and hashes contents
            var gameFiles = await HashCalculator.CalculateHashesAsync(filePath, token);

            // Check if extraction failed
            if (gameFiles.Count == 1 && !string.IsNullOrEmpty(gameFiles[0].ErrorMessage))
            {
                return (null, string.Empty);
            }

            // For archives, check each file inside. For regular files, there's just one entry.
            foreach (var gameFile in gameFiles)
            {
                // Try SHA256 first (most reliable), then SHA1, then MD5, then CRC
                if (!string.IsNullOrEmpty(gameFile.Sha256) &&
                    _romDatabaseBySha256.TryGetValue(gameFile.Sha256, out var romBySha256))
                {
                    if (romBySha256.Size == gameFile.FileSize)
                    {
                        return (romBySha256, "SHA256");
                    }
                }

                token.ThrowIfCancellationRequested();

                if (!string.IsNullOrEmpty(gameFile.Sha1) &&
                    _romDatabaseBySha1.TryGetValue(gameFile.Sha1, out var romBySha1))
                {
                    if (romBySha1.Size == gameFile.FileSize)
                    {
                        return (romBySha1, "SHA1");
                    }
                }

                token.ThrowIfCancellationRequested();

                if (!string.IsNullOrEmpty(gameFile.Md5) &&
                    _romDatabaseByMd5.TryGetValue(gameFile.Md5, out var romByMd5))
                {
                    if (romByMd5.Size == gameFile.FileSize)
                    {
                        return (romByMd5, "MD5");
                    }
                }

                token.ThrowIfCancellationRequested();

                if (!string.IsNullOrEmpty(gameFile.Crc32) &&
                    _romDatabaseByCrc.TryGetValue(gameFile.Crc32, out var romByCrc))
                {
                    if (romByCrc.Size == gameFile.FileSize)
                    {
                        return (romByCrc, "CRC32");
                    }
                }
            }

            return (null, string.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (FileSystemHelper.IsUserEnvironmentError(ex))
        {
            // Cloud-only files and permission problems are environment conditions,
            // not application bugs: log at Information level so no bug report is sent.
            LoggerService.LogInfo("Validation", $"Could not access '{filePath}': {ex.Message}");
            return (null, string.Empty);
        }
        catch (Exception ex)
        {
            // LogError already forwards the report to the bug report API via the Serilog sink.
            LoggerService.LogError("Validation", $"Error finding ROM by hash for '{filePath}': {ex.Message}");
            return (null, string.Empty);
        }
    }

    private static async Task RenameFileAsync(string sourcePath, string destPath)
    {
        const int maxRetries = 10;
        const int delayMs = 200;

        // Generate unique destination path to prevent overwriting existing files
        destPath = GetUniqueDestPath(destPath);

        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                await Task.Run(() => File.Move(sourcePath, destPath));
                return;
            }
            catch (FileNotFoundException ex)
            {
                throw new IOException($"Source file not found: {sourcePath}", ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == maxRetries)
                {
                    throw new IOException($"Failed to rename file after {maxRetries} attempts: {ex.Message}", ex);
                }

                await Task.Delay(delayMs * attempt);
            }
        }
    }

    private async Task MoveFileAsync(string sourcePath, string destPath)
    {
        const int maxRetries = 10;
        const int delayMs = 200;

        // Generate unique destination path to prevent overwriting existing files (Issue 11 fix)
        destPath = GetUniqueDestPath(destPath);

        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                var destDir = Path.GetDirectoryName(destPath);
                if (destDir != null) Directory.CreateDirectory(destDir);
                await Task.Run(() => File.Move(sourcePath, destPath));
                return;
            }
            catch (FileNotFoundException)
            {
                LogMessage($"   -> File not found, cannot move: {Path.GetFileName(sourcePath)}");
                return;
            }
            catch (IOException ex) when (FileSystemHelper.IsDiskFullError(ex))
            {
                LogMessage($"   -> FAILED to move {Path.GetFileName(sourcePath)}: Disk is full.");
                _mainWindow.UpdateStatusBarMessage("Cannot move file - disk is full.");
                _diskSpaceExhausted = true;
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                if (attempt == maxRetries)
                {
                    LogMessage($"   -> File locked after {maxRetries} attempts: {Path.GetFileName(sourcePath)}");
                    _mainWindow.UpdateStatusBarMessage($"File is locked: {Path.GetFileName(sourcePath)}");

                    var result = await DialogService.ShowAsync(_mainWindow,
                        $"The file '{Path.GetFileName(sourcePath)}' is locked by another process.\n\n" +
                        "Please close the application using this file, then click Retry.",
                        "File In Use",
                        DialogButtons.RetryCancel,
                        DialogIcon.Warning);

                    if (result == DialogResult.Retry)
                    {
                        attempt = 0; // Reset retry counter
                        continue;
                    }

                    LogMessage($"   -> User cancelled moving {Path.GetFileName(sourcePath)}");
                    return;
                }

                await Task.Delay(delayMs * attempt);
            }
            catch (Exception ex)
            {
                LogMessage($"   -> FAILED to move {Path.GetFileName(sourcePath)}. Error: {ex.Message}");
                _mainWindow.UpdateStatusBarMessage($"Failed to move {Path.GetFileName(sourcePath)}.");
                _ = _mainWindow.BugReportService.SendBugReportAsync(
                    $"Error moving file from '{sourcePath}' to '{destPath}'", ex);
                return;
            }
        }
    }

    /// <summary>
    /// Gets the archive entry name for a file extracted into a temporary directory:
    /// the path relative to the extraction root, using forward slashes.
    /// </summary>
    /// <param name="tempDir">The extraction root directory.</param>
    /// <param name="filePath">The extracted file path.</param>
    /// <returns>The normalized entry name (e.g. "folder/file.bin").</returns>
    private static string GetArchiveEntryName(string tempDir, string filePath)
    {
        return Path.GetRelativePath(tempDir, filePath).Replace('\\', '/');
    }

    private static string GetUniqueDestPath(string destPath)
    {
        if (!File.Exists(destPath))
        {
            return destPath;
        }

        // File already exists, generate a unique name by appending (1), (2), etc.
        var directory = Path.GetDirectoryName(destPath) ?? string.Empty;
        var fileNameWithoutExt = Path.GetFileNameWithoutExtension(destPath);
        var extension = Path.GetExtension(destPath);
        var counter = 1;

        string newDestPath;
        do
        {
            newDestPath = Path.Combine(directory, $"{fileNameWithoutExt} ({counter}){extension}");
            counter++;
        } while (File.Exists(newDestPath));

        return newDestPath;
    }

    /// <summary>
    /// Prepares a temporary directory with sufficient disk space for archive processing.
    /// Tries the default temp path first, then falls back to other drives.
    /// Sets <see cref="_diskSpaceExhausted"/> and sends a bug report if no drive has enough space.
    /// </summary>
    /// <param name="archivePath">Path to the archive being processed.</param>
    /// <param name="archiveFileName">Filename of the archive for logging.</param>
    /// <returns>The path to a temporary directory, or null if no suitable location was found.</returns>
    private string? PrepareArchiveTempDirectory(string archivePath, string archiveFileName)
    {
        long requiredSpace;
        try
        {
            var uncompressedSize = TempDirectoryHelper.GetArchiveUncompressedSize(archivePath);
            var archiveSize = new FileInfo(archivePath).Length;
            requiredSpace = (uncompressedSize * 2) + (archiveSize * 2);
        }
        catch (Exception ex)
        {
            LoggerService.LogDebug("ValidatePage",
                $"Could not determine archive size for '{archiveFileName}': {ex.Message}");
            requiredSpace = 1024L * 1024 * 1024; // 1GB fallback if size cannot be determined
        }

        var tempDir =
            TempDirectoryHelper.FindTempDirectoryWithSpace(requiredSpace, archivePath, out var warningMessage);
        if (tempDir == null)
        {
            _diskSpaceExhausted = true;
            LogMessage(warningMessage ??
                       $"[WARNING] Insufficient disk space on all drives for archive '{archiveFileName}'.");
            _ = _mainWindow.BugReportService.SendBugReportAsync(
                $"Disk space exhausted on all drives while processing archive '{archiveFileName}' (required: {TempDirectoryHelper.FormatBytes(requiredSpace)})",
                new InvalidOperationException("No available drive with sufficient space for archive processing."));
            return null;
        }

        if (!string.IsNullOrEmpty(warningMessage))
        {
            LogMessage(warningMessage);
        }

        return tempDir;
    }

    private async Task DeleteFileAsync(string filePath, string fileName)
    {
        const int maxRetries = 10;
        const int delayMs = 200;

        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                await Task.Run(() => File.Delete(filePath));
                Interlocked.Increment(ref _deletedCount);
                LogMessage($"   -> DELETED: {fileName}");
                return;
            }
            catch (FileNotFoundException)
            {
                LogMessage($"   -> File not found, cannot delete: {fileName}");
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == maxRetries)
                {
                    LogMessage($"   -> FAILED to delete {fileName} after {maxRetries} attempts. Error: {ex.Message}");
                    _mainWindow.UpdateStatusBarMessage($"Failed to delete {fileName}.");
                    _ = _mainWindow.BugReportService.SendBugReportAsync(
                        $"Error deleting file '{filePath}' after {maxRetries} attempts", ex);
                    return;
                }

                await Task.Delay(delayMs * attempt);
            }
            catch (Exception ex)
            {
                LogMessage($"   -> FAILED to delete {fileName}. Error: {ex.Message}");
                _mainWindow.UpdateStatusBarMessage($"Failed to delete {fileName}.");
                _ = _mainWindow.BugReportService.SendBugReportAsync($"Error deleting file '{filePath}'", ex);
                return;
            }
        }
    }

    #region UI and Control Methods

    private async Task BrowseRomsFolderAsync()
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is null)
            {
                return;
            }

            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select the folder containing your ROM files",
                AllowMultiple = false
            });

            var folderPath = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
            if (string.IsNullOrEmpty(folderPath)) return;

            RomsFolderTextBox.Text = folderPath;
            LogMessage($"ROMs folder selected: {folderPath}");
            _mainWindow.UpdateStatusBarMessage($"ROMs folder selected: {Path.GetFileName(folderPath)}");
        }
        catch (Exception ex)
        {
            LoggerService.LogException("ValidatePage", ex, "Error selecting ROMs folder");
        }
    }

    private async Task BrowseDatFileAsync()
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is null)
            {
                return;
            }

            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select the DAT file",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("DAT files") { Patterns = ["*.dat", "*.xml"] },
                    FilePickerFileTypes.All
                ]
            });

            var selectedDatFileName = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (string.IsNullOrEmpty(selectedDatFileName)) return;

            DatFileTextBox.Text = selectedDatFileName;
            LogMessage($"DAT file selected: {selectedDatFileName}");
            _mainWindow.UpdateStatusBarMessage(
                $"DAT file selected: {Path.GetFileName(selectedDatFileName)}. Loading...");
            await LoadDatFileAsync(selectedDatFileName);
        }
        catch (Exception ex)
        {
            _ = _mainWindow.BugReportService.SendBugReportAsync("Exception during BrowseDatFileButton_Click", ex);
        }
    }

    private async Task DownloadDatFilesAsync()
    {
        const string noIntroUrl = "https://no-intro.org/";
        try
        {
            Process.Start(new ProcessStartInfo(noIntroUrl) { UseShellExecute = true });
            LogMessage($"Opened browser to download DAT files from: {noIntroUrl}");
            _mainWindow.UpdateStatusBarMessage("Opened no-intro.org for DAT files.");
        }
        catch (Exception ex)
        {
            await ShowErrorAsync($"Unable to open browser to {noIntroUrl}: {ex.Message}");
            _ = _mainWindow.BugReportService.SendBugReportAsync(
                $"Error opening no-intro.org for DAT files: {noIntroUrl}", ex);
        }
    }

    private void CancelValidation()
    {
        try
        {
            lock (_ctsLock)
            {
                _cts?.Cancel();
            }

            LogMessage("Cancellation requested. Finishing current operations...");
            _mainWindow.UpdateStatusBarMessage("Validation canceled.");
        }
        catch (Exception ex)
        {
            LoggerService.LogException("ValidatePage", ex, "Error cancelling validation");
        }
    }

    private void SetControlsState(bool enabled)
    {
        BrowseRomsFolderButton.IsEnabled = enabled;
        BrowseDatFileButton.IsEnabled = enabled;
        MoveSuccessCheckBox.IsEnabled = enabled;
        MoveFailedCheckBox.IsEnabled = enabled;
        DeleteFailedCheckBox.IsEnabled = enabled;
        RenameMatchedFilesCheckBox.IsEnabled = enabled;
        DownloadDatFilesButton.IsEnabled = enabled;
        StartValidationButton.IsEnabled = enabled;
        CancelButton.IsVisible = !enabled;
        CancelButton.IsEnabled = !enabled;

        if (enabled)
        {
            ProgressBar.Value = 0;
            ProgressText.Text = "";
            _mainWindow.UpdateStatusBarMessage("Ready.");
        }
        else
        {
            _mainWindow.UpdateStatusBarMessage("Validation in progress...");
        }
    }

    private void AppendLog(string text)
    {
        LogViewer.Text += text;
        LogViewer.CaretIndex = LogViewer.Text?.Length ?? 0;
    }

    private void LogMessage(string message)
    {
        var timestampedMessage = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        // Fire-and-forget UI update: intentional, so discard the result (MA0134)
        _ = Dispatcher.UIThread.InvokeAsync(() =>
        {
            AppendLog($"{timestampedMessage}{Environment.NewLine}");
        }, DispatcherPriority.Background);
    }

    private async Task LogMessageAsync(string message)
    {
        var timestampedMessage = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            AppendLog($"{timestampedMessage}{Environment.NewLine}");
        }, DispatcherPriority.Background);
    }

    private static async Task FlushUiUpdatesAsync()
    {
        // Force the dispatcher to process pending UI updates
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Render);
    }

    private void ResetOperationStats()
    {
        _totalFilesToProcess = 0;
        _successCount = 0;
        _failCount = 0;
        _unknownCount = 0;
        _renamedCount = 0;
        _deletedCount = 0;
        _duplicateCount = 0;
        _operationTimer.Reset();
        UpdateStatsDisplay();
        UpdateProcessingTimeDisplay();
        ProgressBar.Value = 0;
        ProgressText.Text = string.Empty;
    }

    private void UpdateStatsDisplay()
    {
        // Fire-and-forget UI update: intentional, so discard the result (MA0134)
        _ = Dispatcher.UIThread.InvokeAsync(() =>
        {
            TotalFilesValue.Text = _totalFilesToProcess.ToString(CultureInfo.InvariantCulture);
            SuccessValue.Text = _successCount.ToString(CultureInfo.InvariantCulture);
            FailedValue.Text = _failCount.ToString(CultureInfo.InvariantCulture);
            UnknownValue.Text = _unknownCount.ToString(CultureInfo.InvariantCulture);
            RenamedValue.Text = _renamedCount.ToString(CultureInfo.InvariantCulture);
            DeletedValue.Text = _deletedCount.ToString(CultureInfo.InvariantCulture);
            DuplicateValue.Text = _duplicateCount.ToString(CultureInfo.InvariantCulture);
        });
    }

    private void UpdateProcessingTimeDisplay()
    {
        var elapsed = _operationTimer.Elapsed;
        // Fire-and-forget UI update: intentional, so discard the result (MA0134)
        _ = Dispatcher.UIThread.InvokeAsync(() => ProcessingTimeValue.Text = $@"{elapsed:hh\:mm\:ss}");
    }

    private void UpdateProgressDisplay(int current, int total, string currentFileName)
    {
        var percentage = total == 0 ? 0 : (double)current / total * 100;
        // Fire-and-forget UI update: intentional, so discard the result (MA0134)
        _ = Dispatcher.UIThread.InvokeAsync(() =>
        {
            ProgressText.Text = $"Validating file {current} of {total}: {currentFileName} ({percentage:F1}%)";
            ProgressBar.Value = current;
        });
    }

    private void ClearDatInfoDisplay()
    {
        // Fire-and-forget UI update: intentional, so discard the result (MA0134)
        _ = Dispatcher.UIThread.InvokeAsync(() =>
        {
            DatNameTextBlock.Text = "N/A";
            DatDescriptionTextBlock.Text = "N/A";
            DatVersionTextBlock.Text = "N/A";
            DatAuthorTextBlock.Text = "N/A";
            DatHomepageTextBlock.Text = "N/A";
            DatUrlTextBlock.Text = "N/A";
            DatRomCountTextBlock.Text = "0";
        });
    }

    private void ClearRomDatabase()
    {
        // Clear all ROM lookup dictionaries to prevent stale data (Issue 10 fix)
        _romDatabase = new(StringComparer.OrdinalIgnoreCase);
        _romDatabaseBySha1 = new(StringComparer.OrdinalIgnoreCase);
        _romDatabaseByMd5 = new(StringComparer.OrdinalIgnoreCase);
        _romDatabaseByCrc = new(StringComparer.OrdinalIgnoreCase);
        _romDatabaseBySha256 = new(StringComparer.OrdinalIgnoreCase);
        _loadedDatFilePath = string.Empty;
        _loadedDatFileTimestamp = DateTime.MinValue;
    }

    private async Task LogOperationSummaryAsync()
    {
        LogMessage("");
        LogMessage("--- Validation Completed ---");
        LogMessage($"Total files scanned: {_totalFilesToProcess}");
        LogMessage($"Successful: {_successCount}");
        LogMessage($"Failed: {_failCount}");
        LogMessage($"Unknown: {_unknownCount}");
        LogMessage($"Renamed: {_renamedCount}");
        LogMessage($"Deleted: {_deletedCount}");
        LogMessage($"Duplicates: {_duplicateCount}");
        LogMessage($@"Total time: {_operationTimer.Elapsed:hh\:mm\:ss}");
        _mainWindow.UpdateStatusBarMessage("Validation complete.");

        var summaryText =
            $"Validation complete.\n\nSuccessful: {_successCount}\nFailed: {_failCount}\nUnknown: {_unknownCount}\nRenamed: {_renamedCount}\nDeleted: {_deletedCount}\nDuplicates: {_duplicateCount}";
        await DialogService.ShowAsync(_mainWindow, summaryText, "Validation Complete",
            DialogButtons.Ok, DialogIcon.Info);
    }

    private Task ShowErrorAsync(string message)
    {
        return DialogService.ShowAsync(_mainWindow, message, "Error", DialogButtons.Ok, DialogIcon.Error);
    }

    /// <summary>
    /// Disposes of resources used by the ValidatePage.
    /// Cancels ongoing operations and cleans up resources.
    /// </summary>
    public void Dispose()
    {
        try
        {
            lock (_ctsLock)
            {
                _cts?.Cancel(); // Cancel any ongoing operation
                _cts?.Dispose();
            }
        }
        catch (Exception ex)
        {
            LoggerService.LogException("ValidatePage", ex, "Error during Dispose");
        }

        GC.SuppressFinalize(this);
    }

    #endregion

    #region Archive Helpers

    /// <summary>
    /// Checks if files inside an archive have the correct filenames according to the DAT.
    /// If the internal filename doesn't match the expected ROM name, renames it.
    /// This is called when the outer archive filename already matches the DAT.
    /// </summary>
    /// <param name="archivePath">Path to the archive file.</param>
    /// <param name="expectedRoms">The expected ROM entries from the DAT file.</param>
    /// <param name="archiveFileName">The archive file name used for logging.</param>
    /// <returns>The path to the archive after processing (unchanged when no fix was needed).</returns>
    private async Task<string> FixArchiveInternalFilenamesAsync(string archivePath, List<Rom> expectedRoms,
        string archiveFileName)
    {
        var tempDir = PrepareArchiveTempDirectory(archivePath, archiveFileName);
        if (tempDir == null)
        {
            return archivePath; // Disk space exhausted or initialization failed - skip this archive
        }

        try
        {
            var extractedFiles = await TryExtractArchiveAsync(archivePath, tempDir, archiveFileName,
                "internal filename check");
            if (extractedFiles == null || extractedFiles.Count == 0)
            {
                return archivePath; // Extraction failed or archive is empty, nothing to fix
            }

            // Build a mapping of which files need to be renamed
            var renameMapping = new List<(string OriginalPath, string NewName)>();
            var anyRenameNeeded = false;

            foreach (var sourceFile in extractedFiles)
            {
                var sourceFileName = Path.GetFileName(sourceFile);
                var targetFileName = GetArchiveEntryName(tempDir, sourceFile);

                // Find the expected ROM that matches this internal file
                foreach (var expectedRom in expectedRoms)
                {
                    // Check if this internal file matches the expected ROM by computing its hash
                    // and comparing with the expected ROM's hashes
                    if (await DoesInternalFileMatchRomAsync(sourceFile, expectedRom))
                    {
                        // Found a match - check if filename needs fixing
                        if (!string.Equals(sourceFileName, expectedRom.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            targetFileName = Path.GetFileName(expectedRom.Name);
                            anyRenameNeeded = true;
                        }

                        break;
                    }
                }

                renameMapping.Add((sourceFile, targetFileName));
            }

            if (!anyRenameNeeded)
            {
                return archivePath; // All internal filenames are correct
            }

            var finalArchivePath = await RepackArchiveAsync(archivePath, renameMapping, archiveFileName, tempDir);

            Interlocked.Increment(ref _renamedCount);
            var isRarFile = archivePath.EndsWith(".rar", StringComparison.OrdinalIgnoreCase);
            var actionMessage = isRarFile
                ? $"[RENAMED INTERNAL + CONVERTED TO ZIP] {archiveFileName}"
                : $"[RENAMED INTERNAL] {archiveFileName}";
            LogMessage($"{actionMessage} - Fixed internal filename(s) to match DAT");
            return finalArchivePath;
        }
        finally
        {
            await TempDirectoryHelper.CleanupTempDirectoryAsync(tempDir);
        }
    }

    /// <summary>
    /// Extracts an archive into the specified temporary directory.
    /// Corrupt archives are logged at Information level (no bug report) because they
    /// are a user-environment condition; disk-full failures are reported.
    /// </summary>
    /// <param name="archivePath">Path to the archive file.</param>
    /// <param name="tempDir">The temporary directory to extract into.</param>
    /// <param name="archiveFileName">The archive file name used for logging.</param>
    /// <param name="operationDescription">Description of the operation for messages.</param>
    /// <returns>The extracted file paths, or null when extraction failed.</returns>
    private async Task<List<string>?> TryExtractArchiveAsync(string archivePath, string tempDir,
        string archiveFileName, string operationDescription)
    {
        try
        {
            await Task.Run(() => ArchiveService.ExtractToDirectory(archivePath, tempDir));
            return [.. Directory.GetFiles(tempDir, "*", SearchOption.AllDirectories)];
        }
        catch (Exception extractEx)
        {
            // SharpCompress could not read the archive; try the 7za fallback on a clean directory.
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
            catch (Exception cleanupEx)
            {
                LoggerService.LogDebug("ArchiveRepack",
                    $"Could not reset temp directory '{tempDir}': {cleanupEx.Message}");
            }

            var fallbackSucceeded =
                await SevenZipProcess.ExtractArchiveAsync(archivePath, tempDir, CancellationToken.None);
            if (fallbackSucceeded)
            {
                LoggerService.LogInfo("ArchiveRepack",
                    $"Archive '{archiveFileName}' was extracted using the 7za fallback.");
                return [.. Directory.GetFiles(tempDir, "*", SearchOption.AllDirectories)];
            }

            var errorMsg = $"Failed to extract archive '{archiveFileName}' for {operationDescription}";
            if (FileSystemHelper.IsDiskFullError(extractEx))
            {
                LoggerService.LogException("ArchiveRepack", extractEx, errorMsg + " - DISK FULL");
                _ = _mainWindow.BugReportService.SendBugReportAsync(errorMsg, extractEx);
            }
            else
            {
                LoggerService.LogInfo("ArchiveRepack", $"{errorMsg}: {extractEx.Message}");
                LogMessage(
                    $"[WARNING] Archive '{archiveFileName}' appears to be corrupt or damaged. Skipping {operationDescription}.");
            }

            return null;
        }
    }

    /// <summary>
    /// Repacks an archive after its internal files were renamed: renames the extracted
    /// files on disk, compresses them into a temporary archive, replaces the original
    /// and finalizes the output. Zip archives are created with SharpCompress; 7z
    /// archives are created with the 7za fallback; RAR archives are converted to ZIP
    /// because RAR creation is not supported.
    /// </summary>
    /// <param name="archivePath">Path of the original archive.</param>
    /// <param name="fileMapping">Mapping of extracted file paths to their desired entry names.</param>
    /// <param name="archiveFileName">The archive file name used for logging.</param>
    /// <param name="tempDir">Temporary directory used for staging the files.</param>
    /// <returns>The final archive path (a ZIP path when a RAR was converted).</returns>
    private async Task<string> RepackArchiveAsync(string archivePath,
        List<(string OriginalPath, string NewName)> fileMapping, string archiveFileName, string tempDir)
    {
        var is7ZFile = archivePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase);
        var isRarFile = archivePath.EndsWith(".rar", StringComparison.OrdinalIgnoreCase);
        var outputArchivePath = isRarFile ? Path.ChangeExtension(archivePath, ".zip") : archivePath;

        // Never overwrite an unrelated archive that already uses the converted name
        // (e.g. a valid game.zip next to the game.rar being converted).
        if (!string.Equals(outputArchivePath, archivePath, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(outputArchivePath))
        {
            var uniquePath = GetUniqueDestPath(outputArchivePath);
            LogMessage(
                $"[WARNING] '{Path.GetFileName(outputArchivePath)}' already exists; the converted archive will be saved as '{Path.GetFileName(uniquePath)}'.");
            outputArchivePath = uniquePath;
        }

        // Rename the extracted files on disk before compression. Entry names preserve
        // the internal folder structure; only files renamed to match a DAT entry are
        // moved to the root of the new archive.
        var renamedFiles = new List<(string Path, string EntryName)>();
        foreach (var (originalPath, newName) in fileMapping)
        {
            var targetFileName = Path.GetFileName(newName);
            var newPath = Path.Combine(
                Path.GetDirectoryName(originalPath) ?? throw new InvalidOperationException(
                    "Could not determine directory for extracted archive file."),
                targetFileName);

            if (!string.Equals(Path.GetFileName(originalPath), targetFileName, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(newPath))
                {
                    File.Delete(newPath);
                }

                File.Move(originalPath, newPath);
            }
            else
            {
                newPath = originalPath; // Same file, no rename needed
            }

            renamedFiles.Add((newPath, newName.Replace('\\', '/')));
        }

        var tempArchivePath = outputArchivePath + ".tmp";
        try
        {
            await CreateArchiveFromRenamedFilesAsync(renamedFiles, tempArchivePath, is7ZFile, tempDir);
        }
        catch (Exception compressEx)
        {
            var archiveType = is7ZFile ? "7z" : "zip";
            var errorMsg = $"Failed to compress {archiveType} archive '{archiveFileName}' after fixing internal filenames";
            LoggerService.LogException("ArchiveRepack", compressEx, errorMsg);
            _ = _mainWindow.BugReportService.SendBugReportAsync(errorMsg, compressEx);
            throw new InvalidOperationException($"Archive compression failed: {compressEx.Message}", compressEx);
        }

        // Delete the original archive only after successful compression
        try
        {
            File.Delete(archivePath);
        }
        catch (Exception deleteEx)
        {
            var errorMsg = $"Failed to delete original archive '{archiveFileName}' after repackaging";
            LoggerService.LogException("ArchiveRepack", deleteEx, errorMsg);
            _ = _mainWindow.BugReportService.SendBugReportAsync(errorMsg, deleteEx);
            throw new InvalidOperationException($"Cannot delete original archive: {deleteEx.Message}", deleteEx);
        }

        // Replace original with newly created archive
        try
        {
            File.Move(tempArchivePath, outputArchivePath, true);
        }
        catch (Exception moveEx)
        {
            var errorMsg = $"Failed to move repackaged archive '{archiveFileName}' to final location";
            LoggerService.LogException("ArchiveRepack", moveEx, errorMsg);
            _ = _mainWindow.BugReportService.SendBugReportAsync(errorMsg, moveEx);
            throw new InvalidOperationException($"Cannot finalize archive: {moveEx.Message}", moveEx);
        }

        return outputArchivePath;
    }

    /// <summary>
    /// Creates the repackaged archive with SharpCompress (zip and 7z) and falls back
    /// to the bundled 7za executable when SharpCompress cannot create the archive.
    /// </summary>
    /// <param name="renamedFiles">Files on disk with their desired entry names.</param>
    /// <param name="tempArchivePath">Temporary output archive path.</param>
    /// <param name="is7ZFile">True when the archive is a 7z archive.</param>
    /// <param name="tempDir">Temporary directory used for staging 7za input files.</param>
    private static async Task CreateArchiveFromRenamedFilesAsync(
        List<(string Path, string EntryName)> renamedFiles, string tempArchivePath, bool is7ZFile, string tempDir)
    {
        var missingFiles = renamedFiles.Where(static file => !File.Exists(file.Path)).ToList();
        if (missingFiles.Count > 0)
        {
            throw new FileNotFoundException(
                $"Cannot create archive: {missingFiles.Count} file(s) not found in temp directory: " +
                string.Join(", ", missingFiles.Select(static file => $"'{file.Path}' (expected entry name: '{file.EntryName}')")) +
                ". This may indicate the archive structure changed during extraction or files were moved unexpectedly.");
        }

        if (renamedFiles.Count == 0)
        {
            throw new InvalidOperationException(
                "No files available to create archive. All extracted files are missing from temp directory.");
        }

        try
        {
            await Task.Run(() =>
            {
                if (is7ZFile)
                {
                    ArchiveService.Create7ZArchive(renamedFiles, tempArchivePath);
                }
                else
                {
                    ArchiveService.CreateZipArchive(renamedFiles, tempArchivePath);
                }
            });
            return;
        }
        catch (Exception ex)
        {
            LoggerService.LogInfo("ArchiveRepack",
                $"SharpCompress could not create the archive: {ex.Message}. Falling back to 7za.");
        }

        // Remove any partially written archive before the fallback runs
        try
        {
            if (File.Exists(tempArchivePath))
            {
                File.Delete(tempArchivePath);
            }
        }
        catch (Exception ex)
        {
            LoggerService.LogDebug("ArchiveRepack", $"Could not remove partial archive '{tempArchivePath}': {ex.Message}");
        }

        // Stage the files with their entry names at the root and invoke the bundled 7za executable.
        var stagingDirectory = Path.Combine(tempDir, "staging");
        Directory.CreateDirectory(stagingDirectory);
        foreach (var (filePath, entryName) in renamedFiles)
        {
            var destination = Path.Combine(stagingDirectory, entryName);
            var destinationDirectory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(destinationDirectory))
            {
                Directory.CreateDirectory(destinationDirectory);
            }

            File.Move(filePath, destination, true);
        }

        var created = await SevenZipProcess.CreateArchiveAsync(stagingDirectory, tempArchivePath, is7ZFile,
            CancellationToken.None);
        if (!created)
        {
            throw new InvalidOperationException(
                "Failed to create the archive. The bundled 7za executable may be missing or the files could not be compressed.");
        }
    }

    /// <summary>
    /// Checks if an internal file from an archive matches a ROM entry by computing its hash.
    /// </summary>
    private static async Task<bool> DoesInternalFileMatchRomAsync(string filePath, Rom expectedRom)
    {
        try
        {
            var fileInfo = new FileInfo(filePath);
            if (fileInfo.Length != expectedRom.Size)
            {
                return false;
            }

            // Compute hashes of the internal file
            using var crc32 = new Crc32Algorithm();
            using var md5 = MD5.Create();
            using var sha1 = SHA1.Create();
            using var sha256 = SHA256.Create();

            await using var fileStream =
                new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);

            var buffer = new byte[65536];
            int bytesRead;
            while ((bytesRead = await fileStream.ReadAsync(buffer)) > 0)
            {
                crc32.TransformBlock(buffer, 0, bytesRead, null, 0);
                md5.TransformBlock(buffer, 0, bytesRead, null, 0);
                sha1.TransformBlock(buffer, 0, bytesRead, null, 0);
                sha256.TransformBlock(buffer, 0, bytesRead, null, 0);
            }

            crc32.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            sha1.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);

            var actualCrc32 = Convert.ToHexStringLower(crc32.Hash ?? []);
            var actualMd5 = Convert.ToHexStringLower(md5.Hash ?? []);
            var actualSha1 = Convert.ToHexStringLower(sha1.Hash ?? []);
            var actualSha256 = Convert.ToHexStringLower(sha256.Hash ?? []);

            // Check all available hashes
            if (!string.IsNullOrEmpty(expectedRom.Crc) &&
                !actualCrc32.Equals(expectedRom.Crc, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrEmpty(expectedRom.Md5) &&
                !actualMd5.Equals(expectedRom.Md5, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrEmpty(expectedRom.Sha1) &&
                !actualSha1.Equals(expectedRom.Sha1, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrEmpty(expectedRom.Sha256) &&
                !actualSha256.Equals(expectedRom.Sha256, StringComparison.OrdinalIgnoreCase))
                return false;

            return true;
        }
        catch (Exception ex)
        {
            LoggerService.LogInfo("ValidatePage",
                $"Could not compare internal archive file '{filePath}' with ROM '{expectedRom.Name}': {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Renames the file inside an archive to match the target name specified in the DAT entry.
    /// For 7z files: extracts contents, renames file, repackages as 7z using the 7za fallback.
    /// For zip files: extracts contents, renames file, repackages as zip using SharpCompress.
    /// For rar files: extracts contents, renames file, converts to zip using SharpCompress (RAR creation not supported).
    /// </summary>
    /// <param name="archivePath">Path to the archive file.</param>
    /// <param name="targetRom">The DAT entry whose hash matched the archive content.</param>
    /// <returns>The path to the final archive (a ZIP path when a RAR was converted).</returns>
    private async Task<string> RenameFileInsideArchiveAsync(string archivePath, Rom targetRom)
    {
        var archiveFileName = Path.GetFileName(archivePath);
        var tempDir = PrepareArchiveTempDirectory(archivePath, archiveFileName);
        if (tempDir == null)
        {
            throw new InvalidOperationException(
                "Cannot rename file inside archive: insufficient disk space or initialization failed.");
        }

        try
        {
            var extractedFiles = await TryExtractArchiveAsync(archivePath, tempDir, archiveFileName,
                "internal file rename");
            if (extractedFiles == null)
            {
                throw new InvalidOperationException("Archive extraction failed: the archive is corrupt or damaged.");
            }

            if (extractedFiles.Count == 0)
            {
                var errorMsg =
                    $"Archive '{archiveFileName}' is empty or extraction failed - no files found in temp directory";
                LoggerService.LogInfo("ArchiveRepack", errorMsg);
                throw new InvalidOperationException("Archive is empty or extraction failed.");
            }

            // Build a mapping of original paths to new entry names
            var fileMapping = new List<(string OriginalPath, string NewName)>();
            var targetFileRenamed = false;

            foreach (var sourceFile in extractedFiles)
            {
                var destFileName = GetArchiveEntryName(tempDir, sourceFile);

                // Rename the internal file whose content matches the DAT entry.
                // Never rename an arbitrary file: if nothing matches, leave the
                // archive untouched (the outer rename already succeeded).
                if (!targetFileRenamed && await DoesInternalFileMatchRomAsync(sourceFile, targetRom))
                {
                    destFileName = Path.GetFileName(targetRom.Name);
                    targetFileRenamed = true;
                }

                fileMapping.Add((sourceFile, destFileName));
            }

            if (!targetFileRenamed)
            {
                LoggerService.LogInfo("ArchiveRepack",
                    $"No internal file in '{archiveFileName}' matched '{targetRom.Name}'; archive left unchanged.");
                return archivePath;
            }

            return await RepackArchiveAsync(archivePath, fileMapping, archiveFileName, tempDir);
        }
        finally
        {
            // Cleanup temp directory with error logging
            await TempDirectoryHelper.CleanupTempDirectoryAsync(tempDir);
        }
    }

    #endregion
}

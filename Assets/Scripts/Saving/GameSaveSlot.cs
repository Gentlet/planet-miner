using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

#if UNITY_EDITOR
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Assembly-CSharp-Editor")]
#endif

public enum GameSaveStatusEnum
{
    Missing,
    Success,
    Corrupt,
    Incompatible,
    IoError,
    ConfirmOverwrite,
    HeaderOnly,
    Changed,
    RecoveryRequired
}

internal readonly struct GameWorldReadResult
{
    public readonly GameSaveStatusEnum Status;
    public readonly GameWorldSnapshot Snapshot;
    public readonly DateTimeOffset SavedAtUtc;
    public readonly string Identity;
    public readonly ushort SchemaVersion;
    public readonly bool IsPreviousFile;
    public bool HasVerifiedHeader => SchemaVersion != 0;
    public bool IsGameVersionMismatch => Status == GameSaveStatusEnum.Incompatible && HasVerifiedHeader && Identity != null;
    internal readonly ContentPackSet Packs;

    public GameWorldReadResult(GameSaveStatusEnum status, GameWorldSnapshot snapshot = null,
        DateTimeOffset savedAt = default, string identity = null, ushort schemaVersion = 0, ContentPackSet packs = null,
        bool isPreviousFile = false)
    {
        Status = status;
        Snapshot = snapshot;
        Packs = snapshot?.Packs ?? packs;
        SavedAtUtc = savedAt;
        Identity = identity;
        SchemaVersion = schemaVersion;
        IsPreviousFile = isPreviousFile;
    }

    public GameWorldReadResult GetSummary()
    {
        return new GameWorldReadResult(Status, savedAt: SavedAtUtc, identity: Identity, schemaVersion: SchemaVersion,
            packs: Packs, isPreviousFile: IsPreviousFile);
    }
}

/// <summary>슬롯의 압축 저장 파일을 검증한 뒤 단일 본 파일을 원자적으로 게시한다.</summary>
public sealed class GameSaveSlot
{
    public const string ContentVersion = "v2-dev-1";
    // 새 게임의 생성 버전을 숫자로 노출한다. 재저장할 때는 스냅샷에 담긴 원래 버전을 기록한다.
    public const int WorldGeneratorVersion = (int)WorldGeneratorVersions.Current;
    internal const string DirectoryName = "Saves";
    internal const string PrimaryName = "slot-01.sav";
    internal const int SlotCount = 3;

    private static readonly SemaphoreSlim SlotAccess = new(1, 1);
    internal string PersistentDataPath { get; }
    internal int Number { get; }
    private readonly string _directory;
    private readonly string _primaryPath;
    private readonly string _lockPath;
    private readonly Action<string, string, string> _replace;
    private readonly Action<string, string> _restore;
    private readonly Action<FileStream, FileStream> _copyRecovery;

    // 이어하기 또는 직전 저장으로 확인한 본 파일과 다른 기존 파일을 교체하려면 별도 사용자 선택이 필요하다.
    private volatile string _trustedPrimary;
    private volatile string _pendingOverwriteIdentity;
    private GameWorldReadResult _pendingOverwriteDetails;

    public GameSaveSlot(string persistentDataPath) : this(persistentDataPath, 1)
    {
    }

    // 슬롯은 한 세션 동안 경로를 바꾸지 않는다. 다른 번호로 옮길 때는 확인한 파일과 덮어쓰기 동의도 공유하지 않는다.
    internal GameSaveSlot(string persistentDataPath, int number) : this(persistentDataPath, number, File.Replace)
    {
    }

    internal GameSaveSlot(string persistentDataPath, int number, Action<string, string, string> replace,
        Action<string, string> restore = null, Action<FileStream, FileStream> copyRecovery = null)
    {
        if (number < 1 || number > SlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(number));
        }
        Number = number;
        PersistentDataPath = Path.GetFullPath(persistentDataPath);
        _directory = Path.Combine(PersistentDataPath, DirectoryName);
        string name = number == 1 ? PrimaryName : "slot-" + number.ToString("D2", CultureInfo.InvariantCulture) + ".sav";
        _primaryPath = Path.Combine(_directory, name);
        _lockPath = _primaryPath + ".lock";
        _replace = replace;
        _restore = restore ?? File.Move;
        _copyRecovery = copyRecovery ?? ((source, copy) => source.CopyTo(copy));
    }

    internal Task<GameWorldReadResult> ReadWorldAsync() => AccessOnWorkerAsync(ReadAndRecoverSlot);

    // 후보를 만드는 동안 다른 프로세스가 슬롯을 바꿀 수 있다. 동일한 경우 기존 본문을 재사용한다.
    internal Task<GameWorldReadResult> RecheckAsync(GameWorldReadResult loaded) =>
        AccessOnWorkerAsync(() => ReadFile(_primaryPath, loaded: loaded));

    internal Task<GameWorldReadResult> ReadSummaryAsync() => AccessOnWorkerAsync(() =>
    {
        var summary = ReadFile(_primaryPath, summaryOnly: true);
        try
        {
            if (summary.Status != GameSaveStatusEnum.Missing || PreviousFiles().Count == 0) return summary;
        }
        catch (Exception error) when (IsAccessFailure(error))
        {
            return new GameWorldReadResult(GameSaveStatusEnum.IoError);
        }
        // 교체가 중단된 슬롯을 빈 슬롯으로 표시하지 않도록 목록에서도 본문 읽기와 같은 복구를 거친다.
        var recovered = ReadAndRecoverSlot();
        return recovered.Status == GameSaveStatusEnum.Success ? ReadFile(_primaryPath, summaryOnly: true) : recovered;
    });

    // 확인 문구와 삭제 동의는 같은 파일 핸들에서 얻는다. 미지원 형식도 원본 전체로 식별한다.
    internal Task<(GameWorldReadResult Summary, string Fingerprint)> ReadDeletionPreviewAsync() =>
        AccessOnWorkerAsync(() =>
        {
            try
            {
                CheckDeletionRoot();
                using var file = OpenPrimaryForRead();
                string fingerprint = DeletionFingerprint(file);
                file.Position = 0;
                DateTimeOffset savedAt = default;
                ushort schema = 0;
                try
                {
                    return (GameSaveContainer.ReadSummary(file, out savedAt, out schema), fingerprint);
                }
                catch (Exception error) when (TryFileStatus(error, out var status) &&
                    status is GameSaveStatusEnum.Corrupt or GameSaveStatusEnum.Incompatible)
                {
                    return (new GameWorldReadResult(status, savedAt: savedAt, schemaVersion: schema), fingerprint);
                }
            }
            catch (Exception error) when (TryFileStatus(error, out var status))
            {
                return (new GameWorldReadResult(status), null);
            }
        });

    // 삭제는 프로필 위의 경로가 다른 저장소로 연결된 경우에도 거부한다.
    private void CheckDeletionRoot()
    {
        for (var folder = new DirectoryInfo(PersistentDataPath); folder != null; folder = folder.Parent)
        {
            CheckEntry(folder.FullName, directory: true);
        }
    }

    private string DeletionFingerprint(Stream file)
    {
        using var hash = SHA256.Create();
        return $"delete:{Number}:" + Convert.ToBase64String(hash.ComputeHash(file));
    }

    internal Task<GameSaveStatusEnum> DeleteConfirmedAsync(string fingerprint) =>
        AccessOnWorkerAsync(() =>
        {
            try
            {
                CheckDeletionRoot();
                using var writeLock = OpenWriteLock();
                CheckDeletionRoot();
                using (var file = OpenPrimaryForRead())
                {
                    if (DeletionFingerprint(file) != fingerprint)
                    {
                        return GameSaveStatusEnum.Changed;
                    }
                }
                // 정상 본 파일 곁의 임시 원본은 이전 저장이다. 남겨 두면 다음 조회에서 삭제한 슬롯이 되살아난다.
                if (PreviousFiles().Count != 0 && ReadFile(_primaryPath).Status == GameSaveStatusEnum.Success)
                {
                    CleanPreviousFiles();
                    if (PreviousFiles().Count != 0) return GameSaveStatusEnum.IoError;
                }
                // 읽기 핸들을 닫은 뒤에도 쓰기 잠금은 유지하고 본 파일 경로만 다시 확인해 삭제한다.
                CheckDeletionRoot();
                CheckPaths();
                File.Delete(_primaryPath);
                _trustedPrimary = null;
                _pendingOverwriteIdentity = null;
                _pendingOverwriteDetails = default;
                LastPublishedSave = default;
                PackMismatch = null;
                return GameSaveStatusEnum.Success;
            }
            catch (Exception error) when (TryFileStatus(error, out var status))
            {
                return status;
            }
        });

    internal GameSaveSlot CreateSession() => new GameSaveSlot(PersistentDataPath, Number);

    // 후보 준비가 끝난 뒤에만 열고 선택 파일과 World를 공개한 직후 닫는다.
    internal FileStream HoldForActivation() => OpenPrimaryForRead();

    // 읽기 핸들을 유지하는 동안 동일한 슬롯의 쓰기와 교체를 막는다.
    private FileStream OpenPrimaryForRead()
    {
        CheckPaths();
        return File.Open(_primaryPath, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    // 쓰기 작업이 ConfirmOverwrite로 완료된 뒤 그 작업이 검증한 파일의 정보를 표시한다.
    internal GameWorldReadResult PendingOverwriteDetails => _pendingOverwriteDetails;
    internal string PackMismatch { get; private set; }
    internal GameWorldReadResult LastPublishedSave { get; private set; }

    internal Task<GameSaveStatusEnum> WriteAsync(GameWorldSnapshot snapshot) =>
        AccessOnWorkerAsync(() => Publish(snapshot, DateTimeOffset.UtcNow));

    internal Task<GameSaveStatusEnum> WriteConfirmedAsync(GameWorldSnapshot snapshot)
    {
        string confirmed = _pendingOverwriteIdentity;
        return AccessOnWorkerAsync(() => Publish(snapshot, DateTimeOffset.UtcNow, confirmedIdentity: confirmed));
    }

    internal void ConfirmRestored(GameWorldReadResult result)
    {
        if (result.Status == GameSaveStatusEnum.Success)
        {
            _trustedPrimary = result.Identity;
        }
    }


    private static async Task<TResult> AccessOnWorkerAsync<TResult>(Func<TResult> operation)
    {
        await SlotAccess.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(operation).ConfigureAwait(false);
        }
        finally
        {
            SlotAccess.Release();
        }
    }

    private static bool IsAccessFailure(Exception error) => error is IOException or UnauthorizedAccessException;

    private GameWorldReadResult ReadAndRecoverSlot()
    {
        // 아직 저장한 적이 없는 프로필에는 조회만으로 폴더나 잠금 파일을 만들지 않는다.
        if (!Directory.Exists(_directory)) return ReadFile(_primaryPath);
        try
        {
            using var writeLock = OpenWriteLock();
            return ReadLockedSlot(identifyCorruptFile: false);
        }
        catch (Exception error) when (IsAccessFailure(error))
        {
            UnityEngine.Debug.LogWarning($"저장 슬롯 접근 실패. {_primaryPath} / {error.Message}");
            return new GameWorldReadResult(GameSaveStatusEnum.IoError);
        }
    }

    // 읽기와 쓰기가 같은 잠금을 소유한 동안에만 임시 원본을 판정하거나 이동/정리한다.
    private GameWorldReadResult ReadLockedSlot(bool identifyCorruptFile)
    {
        var current = ReadFile(_primaryPath, identifyCorruptFile);
        if (current.Status == GameSaveStatusEnum.Success)
        {
            CleanPreviousFiles();
            return current;
        }
        if (current.Status != GameSaveStatusEnum.Missing) return current;

        try
        {
            var paths = PreviousFiles();
            if (paths.Count == 0) return current;
            var restored = RestorePreviousFiles(paths);
            if (restored.Status != GameSaveStatusEnum.Success) return restored;

            // 삭제하려고 읽기 핸들을 놓은 뒤에는 같은 이름의 다른 파일이 생겼을 수 있다.
            foreach (string path in paths)
            {
                var candidate = ReadFile(path);
                if (candidate.Status == GameSaveStatusEnum.Success && candidate.Identity == restored.Identity)
                    TryDeleteRecoveryFile(path);
                else
                    UnityEngine.Debug.LogWarning($"복구 뒤 변경된 임시 원본 정리 보류. {path} / {candidate.Status}");
            }
            return restored;
        }
        catch (Exception error) when (IsAccessFailure(error))
        {
            return RecoveryFailure(error.Message);
        }
    }

    private GameWorldReadResult RestorePreviousFiles(List<string> paths)
    {
        var originals = new List<FileStream>(paths.Count);
        try
        {
            string identity = null;
            foreach (string path in paths)
            {
                var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                originals.Add(file);
                var candidate = ReadFileContents(file, identifyCorruptFile: true);
                if (candidate.Status != GameSaveStatusEnum.Success)
                {
                    // 단일 손상 파일과 식별 가능한 이전 스키마/게임 버전 불일치 파일은 자동 복구하지 않고 기존 덮어쓰기 동의를 받는다.
                    if (paths.Count == 1 && candidate.Identity != null &&
                        candidate.Status is GameSaveStatusEnum.Corrupt or GameSaveStatusEnum.Incompatible)
                    {
                        UnityEngine.Debug.LogWarning($"임시 원본 자동 복구 불가. {path} / {candidate.Status}");
                        return new GameWorldReadResult(candidate.Status, savedAt: candidate.SavedAtUtc,
                            identity: candidate.Identity, schemaVersion: candidate.SchemaVersion, isPreviousFile: true);
                    }
                    return RecoveryFailure($"원본 검증 실패. {path} / {candidate.Status}");
                }
                if (identity != null && identity != candidate.Identity)
                    return RecoveryFailure($"원본 내용 불일치. {paths[0]} / {path}");
                identity = candidate.Identity;
            }
            return PublishRecoveryCopy(originals, identity);
        }
        finally
        {
            foreach (var file in originals) file.Dispose();
        }
    }

    // 본 파일을 재검증할 때까지 모든 원본을 읽기 전용으로 보유하고, 이번에 만든 복사본만 이동한다.
    private GameWorldReadResult PublishRecoveryCopy(List<FileStream> originals, string identity)
    {
        string path = _primaryPath + "." + Guid.NewGuid().ToString("N") + ".recovery.tmp";
        bool created = false;
        try
        {
            using (var copy = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                originals[0].Position = 0;
                _copyRecovery(originals[0], copy);
                copy.Flush(flushToDisk: true);
            }
            var verified = ReadFile(path);
            if (verified.Status != GameSaveStatusEnum.Success || verified.Identity != identity)
                return RecoveryFailure($"복사본 검증 실패. {path} / {verified.Status}");
            foreach (var file in originals)
            {
                var current = ReadFile(file.Name);
                if (current.Status != GameSaveStatusEnum.Success || current.Identity != identity)
                    return RecoveryFailure($"복구 중 원본 변경. {file.Name} / {current.Status}");
            }

            CheckPaths();
            _restore(path, _primaryPath);
            created = false;
            var restored = ReadFile(_primaryPath);
            if (restored.Status != GameSaveStatusEnum.Success || restored.Identity != identity)
                return RecoveryFailure($"복구한 본 파일 검증 실패. {_primaryPath} / {restored.Status}");
            return restored;
        }
        finally
        {
            if (created) TryDeleteRecoveryFile(path);
        }
    }

    private GameWorldReadResult RecoveryFailure(string reason)
    {
        UnityEngine.Debug.LogWarning($"저장 슬롯 자동 복구 실패. {_directory} / {reason}");
        return new GameWorldReadResult(GameSaveStatusEnum.RecoveryRequired);
    }

    private List<string> PreviousFiles()
    {
        string prefix = Path.GetFileName(_primaryPath) + ".";
        const string suffix = ".previous";
        var paths = new List<string>();
        if (!Directory.Exists(_directory)) return paths;
        foreach (string path in Directory.EnumerateFiles(_directory, prefix + "*" + suffix))
        {
            string name = Path.GetFileName(path);
            if (name.Length != prefix.Length + 32 + suffix.Length ||
                !name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(suffix, StringComparison.Ordinal)) continue;
            string token = name.Substring(prefix.Length, 32);
            if (Guid.TryParseExact(token, "N", out var id) && id.ToString("N") == token &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                paths.Add(path);
        }
        return paths;
    }

    // 검증한 본 파일이 있을 때만 정리한다. 하나가 잠겨 있어도 나머지는 처리하고 다음 조회에서 다시 시도한다.
    private void CleanPreviousFiles()
    {
        try
        {
            foreach (string path in PreviousFiles()) TryDeleteRecoveryFile(path);
        }
        catch (Exception error) when (IsAccessFailure(error))
        {
            UnityEngine.Debug.LogWarning($"저장 임시 원본 목록 조회 실패. {_directory} / {error.Message}");
        }
    }

    private static void TryDeleteRecoveryFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (IsAccessFailure(error))
        {
            UnityEngine.Debug.LogWarning($"저장 복구 파일 정리 실패. {path} / {error.Message}");
        }
    }

    private GameSaveStatusEnum Publish(GameWorldSnapshot snapshot, DateTimeOffset savedAt,
        string confirmedIdentity = null)
    {
        try
        {
            PackMismatch = null;
            using var writeLock = OpenWriteLock();
            var existing = ReadLockedSlot(identifyCorruptFile: true);
            var access = CheckOverwrite(existing, snapshot, confirmedIdentity);
            if (access != GameSaveStatusEnum.Success)
            {
                return access;
            }

            var pending = VerifyAndPublish(snapshot, savedAt, existing);
            if (pending.Status != GameSaveStatusEnum.Success)
            {
                return pending.Status;
            }
            if (existing.Status != GameSaveStatusEnum.Missing)
            {
                var published = ReadFile(_primaryPath);
                if (published.Status == GameSaveStatusEnum.Success && published.Identity == pending.Identity)
                    CleanPreviousFiles();
            }
            _trustedPrimary = pending.Identity;
            _pendingOverwriteIdentity = null;
            _pendingOverwriteDetails = default;
            // 성공을 관측한 화면은 다시 읽지 않고 게시한 파일의 시각과 식별자를 사용한다.
            LastPublishedSave = new GameWorldReadResult(GameSaveStatusEnum.Success,
                savedAt: pending.SavedAtUtc, identity: pending.Identity, schemaVersion: pending.SchemaVersion, packs: pending.Packs);
            return GameSaveStatusEnum.Success;
        }
        catch (Exception error) when (TryFileStatus(error, out var status))
        {
            return status;
        }
    }

    private GameSaveStatusEnum CheckOverwrite(GameWorldReadResult existing, GameWorldSnapshot snapshot,
        string confirmedIdentity, bool changedDuringSave = false)
    {
        if (existing.Status == GameSaveStatusEnum.Missing)
        {
            return changedDuringSave ? GameSaveStatusEnum.Missing : GameSaveStatusEnum.Success;
        }
        if (existing.Identity == null)
        {
            return existing.Status == GameSaveStatusEnum.Success ? GameSaveStatusEnum.IoError : existing.Status;
        }
        PackMismatch = existing.Status == GameSaveStatusEnum.Success
            ? ContentPackSet.Incompatibility(existing.Packs, snapshot.Packs) : null;
        if (PackMismatch != null)
        {
            return GameSaveStatusEnum.Incompatible;
        }
        // 확인창이 열렸으면 그때 관측한 파일에만 동의가 적용된다. 그 사이에 돌아온 이전 파일도 다시 확인한다.
        if (!changedDuringSave && existing.Identity == (confirmedIdentity ?? _trustedPrimary))
        {
            return GameSaveStatusEnum.Success;
        }
        _pendingOverwriteDetails = existing.GetSummary();
        _pendingOverwriteIdentity = existing.Identity;
        return GameSaveStatusEnum.ConfirmOverwrite;
    }

    // 슬롯 잠금을 가진 파일 작업자에서만 호출한다. 재시도마다 동의 대상과 검증한 새 파일을 모두 다시 읽는다.
    private GameSaveStatusEnum ReplaceVerifiedSlot(string temporaryPath, GameWorldReadResult existing, string pendingIdentity)
    {
        const int unableToRemoveReplaced = unchecked((int)0x80070497);
        const int maxRetries = 2;
        string previous = _primaryPath + "." + Guid.NewGuid().ToString("N") + ".previous";
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                _replace(temporaryPath, _primaryPath, previous);
                break;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                bool retry = error is IOException && error.HResult == unableToRemoveReplaced && attempt < maxRetries;
                if (retry) Thread.Sleep(10 * (attempt + 1));

                var current = ReadFile(_primaryPath, identifyCorruptFile: true);
                var temporary = ReadFile(temporaryPath);
                // 교체가 이미 끝난 뒤 예외가 보고되면 같은 파일을 두 번 게시하지 않는다.
                if (current.Status == GameSaveStatusEnum.Success && current.Identity == pendingIdentity &&
                    temporary.Status == GameSaveStatusEnum.Missing) break;
                if (current.Status == GameSaveStatusEnum.Missing)
                {
                    var original = ReadFile(previous, identifyCorruptFile: true);
                    if (original.Status != existing.Status || original.Identity != existing.Identity)
                        return RecoveryFailure($"교체 중 원본 검증 실패. {previous} / {original.Status}").Status;
                    try
                    {
                        _restore(previous, _primaryPath);
                    }
                    catch (Exception restoreError) when (IsAccessFailure(restoreError))
                    {
                        return RecoveryFailure($"교체 중 원본 이동 실패. {previous} / {restoreError.Message}").Status;
                    }
                    throw;
                }
                if (!retry || current.Status != existing.Status || current.Identity != existing.Identity ||
                    temporary.Status != GameSaveStatusEnum.Success || temporary.Identity != pendingIdentity ||
                    File.Exists(previous)) throw;
            }
        }

        return GameSaveStatusEnum.Success;
    }

    private FileStream OpenWriteLock()
    {
        CheckPaths();
        Directory.CreateDirectory(_directory);
        CheckPaths();
        return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    // 중단된 저장의 임시 파일을 열거나 잘라내지 않는다. 이번 쓰기가 생성한 경로만 게시 또는 정리한다.
    private GameWorldReadResult VerifyAndPublish(GameWorldSnapshot snapshot, DateTimeOffset savedAt, GameWorldReadResult existing)
    {
        string path = _primaryPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        CheckPaths();
        bool created = false;
        try
        {
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                created = true;
                GameSaveContainer.Write(file, snapshot, savedAt);
                file.Flush(flushToDisk: true);
            }
            var pending = ReadFile(path);
            if (pending.Status == GameSaveStatusEnum.Success)
            {
                CheckPaths();
                CheckEntry(path);
                if (existing.Status == GameSaveStatusEnum.Missing || existing.IsPreviousFile)
                {
                    File.Move(path, _primaryPath);
                }
                else
                {
                    // 외부 동기화는 슬롯 잠금을 따르지 않을 수 있다. 압축과 검증 중 바뀐 파일에 이전 동의를 적용하지 않는다.
                    var latest = ReadFile(_primaryPath, identifyCorruptFile: true, loaded: existing);
                    if (latest.Status != existing.Status || latest.Identity != existing.Identity)
                    {
                        return new GameWorldReadResult(CheckOverwrite(latest, snapshot, null, changedDuringSave: true));
                    }
                    var status = ReplaceVerifiedSlot(path, existing, pending.Identity);
                    if (status != GameSaveStatusEnum.Success) return new GameWorldReadResult(status);
                }
                created = false;
            }
            return pending;
        }
        finally
        {
            if (created)
            {
                CheckEntry(_directory, directory: true);
                CheckEntry(path);
                File.Delete(path);
            }
        }
    }

    // 프로필 아래의 디렉터리와 슬롯 파일은 링크를 경유하지 않는다. 이전 고정 임시 경로도 함께 검사한다.
    private void CheckPaths()
    {
        CheckEntry(_directory, directory: true);
        CheckEntry(_primaryPath);
        CheckEntry(_primaryPath + ".tmp");
        CheckEntry(_lockPath);
    }

    private static void CheckEntry(string path, bool directory = false)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }
        CheckEntryAttributes(path, attributes, directory);
    }

    internal static void CheckEntryAttributes(string path, FileAttributes attributes, bool directory)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0 ||
            ((attributes & FileAttributes.Directory) != 0) != directory)
        {
            throw new IOException($"저장 경로의 링크 또는 잘못된 파일 종류를 확인하세요. {path}");
        }
    }

    private GameWorldReadResult ReadFile(string path, bool identifyCorruptFile = false, bool summaryOnly = false,
        GameWorldReadResult loaded = default)
    {
        try
        {
            CheckPaths();
            if (path != _primaryPath)
            {
                CheckEntry(path);
            }
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (summaryOnly) return GameSaveContainer.ReadSummary(file);
            if (loaded.Status == GameSaveStatusEnum.Success && loaded.Snapshot != null)
            {
                if (GameSaveContainer.Matches(file, loaded.Identity)) return loaded;
                file.Position = 0;
            }
            return ReadFileContents(file, identifyCorruptFile);
        }
        catch (Exception error) when (TryFileStatus(error, out var status))
        {
            return new GameWorldReadResult(status);
        }
    }

    private static GameWorldReadResult ReadFileContents(FileStream file, bool identifyCorruptFile)
    {
        string identity = null;
        DateTimeOffset savedAt = default;
        ushort schemaVersion = 0;
        try
        {
            GameWorldSnapshot snapshot = GameSaveContainer.Read(file, out savedAt, out identity, out schemaVersion);
            return new GameWorldReadResult(GameSaveStatusEnum.Success, snapshot, savedAt, identity, schemaVersion);
        }
        catch (GameSaveVersionMismatchException)
        {
            // 해시와 지원 스키마의 시각까지 검증했다. 팩을 읽기 전 거절된 이 파일에만 덮어쓰기 동의를 받는다.
            return new GameWorldReadResult(GameSaveStatusEnum.Incompatible, savedAt: savedAt,
                identity: identity, schemaVersion: schemaVersion);
        }
        catch (RetiredSaveSchemaException)
        {
            // 확인된 이전 파일의 해시를 기존 덮어쓰기 확인에 사용한다.
            return new GameWorldReadResult(GameSaveStatusEnum.Incompatible, identity: identity);
        }
        catch (Exception error) when (TryFileStatus(error, out var status))
        {
            string corruptIdentity = null;
            if (status == GameSaveStatusEnum.Corrupt && identifyCorruptFile)
            {
                // 확인 문구와 덮어쓰기 동의는 같은 파일 핸들에서 읽은 바이트를 가리킨다.
                file.Position = 0;
                using var hash = SHA256.Create();
                corruptIdentity = "corrupt:" + Convert.ToBase64String(hash.ComputeHash(file));
            }
            // Reader가 컨테이너 해시와 현재 스키마의 시각을 검증한 경우에만 이 시각을 남긴다.
            return new GameWorldReadResult(status, savedAt: savedAt, identity: corruptIdentity,
                schemaVersion: schemaVersion);
        }
    }

    private static bool TryFileStatus(Exception error, out GameSaveStatusEnum status)
    {
        switch (error)
        {
            case FileNotFoundException:
            case DirectoryNotFoundException:
                status = GameSaveStatusEnum.Missing;
                return true;
            case InvalidDataException:
            case EndOfStreamException:
            case DecoderFallbackException:
            case EncoderFallbackException:
                status = GameSaveStatusEnum.Corrupt;
                return true;
            case NotSupportedException:
                status = GameSaveStatusEnum.Incompatible;
                return true;
            case IOException:
            case UnauthorizedAccessException:
                status = GameSaveStatusEnum.IoError;
                return true;
            default:
                status = default;
                return false;
        }
    }
}

using System;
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
    Changed
}

internal readonly struct GameWorldReadResult
{
    public readonly GameSaveStatusEnum Status;
    public readonly GameWorldSnapshot Snapshot;
    public readonly DateTimeOffset SavedAtUtc;
    public readonly string Identity;
    public readonly ushort SchemaVersion;
    public bool HasVerifiedHeader => SchemaVersion != 0;
    internal readonly ContentPackSet Packs;

    public GameWorldReadResult(GameSaveStatusEnum status, GameWorldSnapshot snapshot = null,
        DateTimeOffset savedAt = default, string identity = null, ushort schemaVersion = 0, ContentPackSet packs = null)
    {
        Status = status;
        Snapshot = snapshot;
        Packs = snapshot?.Packs ?? packs;
        SavedAtUtc = savedAt;
        Identity = identity;
        SchemaVersion = schemaVersion;
    }

    public GameWorldReadResult GetSummary()
    {
        return new GameWorldReadResult(Status, savedAt: SavedAtUtc, schemaVersion: SchemaVersion, packs: Packs);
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

    // 이어하기 또는 직전 저장으로 확인한 본 파일과 다른 기존 파일을 교체하려면 별도 사용자 선택이 필요하다.
    private volatile string _trustedPrimary;
    private volatile string _pendingOverwriteIdentity;
    private GameWorldReadResult _pendingOverwriteDetails;

    public GameSaveSlot(string persistentDataPath) : this(persistentDataPath, 1)
    {
    }

    // 슬롯은 한 세션 동안 경로를 바꾸지 않는다. 다른 번호로 옮길 때는 확인한 파일과 덮어쓰기 동의도 공유하지 않는다.
    internal GameSaveSlot(string persistentDataPath, int number)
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
    }

    internal Task<GameWorldReadResult> ReadWorldAsync() => AccessOnWorkerAsync(() => ReadFile(_primaryPath));

    // 후보를 만드는 동안 다른 프로세스가 슬롯을 바꿀 수 있다. 동일한 경우 기존 본문을 재사용한다.
    internal Task<GameWorldReadResult> RecheckAsync(GameWorldReadResult loaded) =>
        AccessOnWorkerAsync(() => ReadFile(_primaryPath, loaded: loaded));

    internal Task<GameWorldReadResult> ReadSummaryAsync() =>
        AccessOnWorkerAsync(() => ReadFile(_primaryPath, summaryOnly: true));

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

    private GameSaveStatusEnum Publish(GameWorldSnapshot snapshot, DateTimeOffset savedAt,
        string confirmedIdentity = null)
    {
        try
        {
            PackMismatch = null;
            using var writeLock = OpenWriteLock();
            var existing = ReadFile(_primaryPath, identifyCorruptFile: true);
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
        if (!changedDuringSave && (existing.Identity == _trustedPrimary || existing.Identity == confirmedIdentity))
        {
            return GameSaveStatusEnum.Success;
        }
        _pendingOverwriteDetails = existing.GetSummary();
        _pendingOverwriteIdentity = existing.Identity;
        return GameSaveStatusEnum.ConfirmOverwrite;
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
                if (existing.Status == GameSaveStatusEnum.Missing)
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
                    File.Replace(path, _primaryPath, null);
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

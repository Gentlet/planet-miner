using System;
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
    ConfirmOverwrite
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

    private static readonly SemaphoreSlim SlotAccess = new(1, 1);
    internal string PersistentDataPath { get; }
    private readonly string _directory;
    private readonly string _primaryPath;
    private readonly string _temporaryPath;

    // 이어하기 또는 직전 저장으로 확인한 본 파일과 다른 기존 파일을 교체하려면 별도 사용자 선택이 필요하다.
    private volatile string _trustedPrimary;
    private volatile string _pendingOverwriteIdentity;
    private GameWorldReadResult _pendingOverwriteDetails;

    public GameSaveSlot(string persistentDataPath)
    {
        PersistentDataPath = Path.GetFullPath(persistentDataPath);
        _directory = Path.Combine(PersistentDataPath, DirectoryName);
        _primaryPath = Path.Combine(_directory, PrimaryName);
        _temporaryPath = _primaryPath + ".tmp";
    }

    internal Task<GameWorldReadResult> ReadWorldAsync() => AccessOnWorkerAsync(() => ReadFile(_primaryPath));

    internal GameSaveSlot CreateSession() => new GameSaveSlot(PersistentDataPath);

    // 후보 준비가 끝난 뒤에만 열고 선택 파일과 World를 공개한 직후 닫는다.
    // 동일한 슬롯의 교체와 쓰기는 막고 기존 비동기 Reader의 검증은 그대로 사용한다.
    internal FileStream HoldForModMatch() => File.Open(_primaryPath, FileMode.Open, FileAccess.Read, FileShare.Read);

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
            if (existing.Status == GameSaveStatusEnum.IoError ||
                (existing.Status == GameSaveStatusEnum.Incompatible && existing.Identity == null))
            {
                return existing.Status;
            }
            PackMismatch = existing.Status == GameSaveStatusEnum.Success
                ? ContentPackSet.Incompatibility(existing.Packs, snapshot.Packs) : null;
            if (PackMismatch != null)
            {
                return GameSaveStatusEnum.Incompatible;
            }
            string identity = existing.Identity;
            if (identity != null && identity != _trustedPrimary && identity != confirmedIdentity)
            {
                _pendingOverwriteDetails = existing.GetSummary();
                _pendingOverwriteIdentity = identity;
                return GameSaveStatusEnum.ConfirmOverwrite;
            }

            GameWorldReadResult pending = WriteAndVerify(_temporaryPath, snapshot, savedAt);
            if (pending.Status != GameSaveStatusEnum.Success)
            {
                return pending.Status;
            }
            if (existing.Status == GameSaveStatusEnum.Missing)
            {
                File.Move(_temporaryPath, _primaryPath);
            }
            else
            {
                File.Replace(_temporaryPath, _primaryPath, null);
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

    private FileStream OpenWriteLock()
    {
        Directory.CreateDirectory(_directory);
        return new FileStream(_primaryPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static GameWorldReadResult WriteAndVerify(string path, GameWorldSnapshot snapshot, DateTimeOffset savedAt)
    {
        using (var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            GameSaveContainer.Write(file, snapshot, savedAt);
            file.Flush(flushToDisk: true);
        }
        return ReadFile(path);
    }

    private static GameWorldReadResult ReadFile(string path, bool identifyCorruptFile = false)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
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

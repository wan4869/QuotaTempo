using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodexGuardian.Core;

namespace CodexGuardian.Providers;

public sealed partial class CodexTokenUsageReader(string? codexHome = null, bool includeQuotaSnapshots = true, DateTimeOffset? monitorStartedAt = null)
{
    private static readonly JsonSerializerOptions DiskCacheJsonOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        IgnoreReadOnlyProperties = true,
    };
    private readonly bool _defaultHome = codexHome is null;
    private readonly string _codexHome = codexHome ?? ResolveCodexHome();
    private readonly string? _cacheDirectory = codexHome is null
        ? Path.Combine(CodexGuardian.Storage.GuardianDataPaths.RootDirectory, CacheDirectoryName)
        : null;
    internal CodexTokenUsageReader(string codexHome, string cacheDirectory, bool includeQuotaSnapshots = true)
        : this(codexHome, includeQuotaSnapshots) => _cacheDirectory = cacheDirectory;

    private static readonly Dictionary<string, WeakReference<ReadState>> Shared = new(StringComparer.OrdinalIgnoreCase);
    private ReadState? _activeState;
    private TokenUsageReport? _lastReport;
    private DateTimeOffset _lastPreviewWrite;
    public bool Incomplete {get;private set;}
    // Protected by the shared reader lock. Clear all row references after copying
    // the immutable report, but reuse the backing storage on the next log append.
    private Dictionary<string,TokenUsageRow> _byResponse = new(StringComparer.Ordinal);
    private DateTimeOffset _reportSince;
    private DateTimeOffset _residentFloor;
    private string? _fallbackModel;
    public string? LatestRecordedModel=>_fallbackModel;
    private Dictionary<string, ReportFile> _reportFiles = new(StringComparer.OrdinalIgnoreCase);
    private sealed record CachedSession(long Length,DateTime Modified,DateTimeOffset Since,
        IReadOnlyList<TokenUsageRow> Rows,string Id,bool Running,DateTimeOffset ActivityAt,IReadOnlyList<CodexWorkSession> Sessions,IReadOnlyList<QuotaSnapshot> Quotas,ConversationContextSnapshot? Context,ModelSelection? Selection);
    private sealed record StoredSession(string CodexHome, CachedSession Data);
    private sealed record ReportFile(CachedSession Data, bool Stable, ModelSelection? LastModel=null);
    private sealed record LogCheckpoint(SessionParser Parser, long ObservedLength,
        DateTime Created, DateTime Modified, long Offset, byte[] Boundary, DateTime LastActivityUtc,long SavedOffset,DateTime LastCacheWrite);
    private const string CacheDirectoryName = "token-record-cache-v10";
    private const long ResumeInterval = 8L * 1024 * 1024;
    private static readonly TimeSpan LiveCheckpointRetention = TimeSpan.FromMinutes(15);
    private static readonly IComparer<QuotaSnapshot> ByCaptureTime =
        Comparer<QuotaSnapshot>.Create((left, right) => left.CapturedAt.CompareTo(right.CapturedAt));
    private sealed class ReadState : SemaphoreSlim
    {
        public ReadState() : base(1) { }
        public readonly Dictionary<string, WeakReference<CachedSession>> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, LogCheckpoint> LiveCheckpoints = new(StringComparer.OrdinalIgnoreCase);
        public readonly JsonSerializerOptions ReadOptions = new() { Converters = { new CachedStrings() } };
    }

    // A cache contains the same model, task, session and quota labels for every row.
    // Reuse exact matches within this home, under its read lock, without interning IDs.
    private sealed class CachedStrings : JsonConverter<string>
    {
        private readonly string?[] _slots = new string?[256];

        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var bytes = reader.ValueSpan;
            if (reader.HasValueSequence || bytes.Length is 0 or > 512) return reader.GetString();
            var slot = (bytes.Length * 31 + bytes[0] * 17 + bytes[bytes.Length / 2] + bytes[^1]) & 255;
            if (_slots[slot] is { } previous && reader.ValueTextEquals(previous)) return previous;
            return _slots[slot] = reader.GetString();
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }

    private ReadState GetState()
    {
        lock (Shared)
        {
            if (_activeState is not null) return _activeState;
            var key = _codexHome + "|" + _cacheDirectory;
            if (Shared.TryGetValue(key, out var weak) && weak.TryGetTarget(out var existing)) return existing;
            foreach (var pair in Shared)
                if (!pair.Value.TryGetTarget(out _)) Shared.Remove(pair.Key);
            var created = new ReadState();
            Shared[key] = new(created);
            return created;
        }
    }

    public IReadOnlyDictionary<string,ConversationContextSnapshot> ContextStates {get;private set;}=new Dictionary<string,ConversationContextSnapshot>();
    public ModelSelection? LatestModelSelection {get;private set;}
    public IReadOnlyList<QuotaSnapshot> QuotaSnapshots {get;private set;}=[];
    public IReadOnlyList<CodexWorkSession> WorkSessions { get; private set; } = [];
    public IReadOnlyDictionary<string, DateTimeOffset> RunningSessions { get; private set; } = new Dictionary<string, DateTimeOffset>();

    public async Task<TokenUsageReport> ReadAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        var state = GetState();
        await state.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (Shared) _activeState = state;
            Incomplete=false;
            var started=DateTimeOffset.UtcNow;
            var report=await ReadCoreAsync(since, _cacheDirectory, state, cancellationToken).ConfigureAwait(false);
            if(!Incomplete && _defaultHome && monitorStartedAt is not null &&
                started-_lastPreviewWrite>=TimeSpan.FromSeconds(30))
            {
                var cutoff=new CodexGuardian.Storage.TokenUsageVisibilityStore().ReadCutoff();
                var midnight=new DateTimeOffset(started.ToOffset(BeijingUsage.Offset).Date,BeijingUsage.Offset);
                if(since==(cutoff>midnight.AddDays(-7) ? cutoff : midnight.AddDays(-7)))
                {
                    DailyUsagePreview.Save(report,started,cutoff);
                    _lastPreviewWrite=started;
                }
            }
            return report;
        }
        finally { state.Release(); }
    }

    // Only release an idle reader. Other readers retain their reports and shared live checkpoints.
    public async Task ReleaseCachedDataAsync()
    {
        var state = GetState();
        await state.WaitAsync().ConfigureAwait(false);
        try
        {
            _lastReport = null;
            _byResponse = new(StringComparer.Ordinal);
            _reportFiles = new(StringComparer.OrdinalIgnoreCase);
            _reportSince = default;
            _residentFloor=default;
            _fallbackModel=null;
            _scopedHistory = null;
            ContextStates = new Dictionary<string, ConversationContextSnapshot>();
            LatestModelSelection = null;
            QuotaSnapshots = [];
            WorkSessions = [];
            RunningSessions = new Dictionary<string, DateTimeOffset>();
            lock (Shared) _activeState = null;
        }
        finally { state.Release(); }
    }

    private async Task<TokenUsageReport> ReadCoreAsync(
        DateTimeOffset since, string? cacheDirectory, ReadState state, CancellationToken cancellationToken)
    {
        var modifiedSince = since > DateTimeOffset.MinValue.AddDays(1) ? since.UtcDateTime.AddDays(-1) : DateTime.MinValue;
        var reportFiles = new Dictionary<string, ReportFile>(_reportFiles.Count, StringComparer.OrdinalIgnoreCase);
        var sameRange = since == _reportSince;
        var unchanged = sameRange;
        var activeSince = DateTime.UtcNow - LiveCheckpointRetention;
        foreach (var pair in state.LiveCheckpoints)
            if (pair.Value.LastActivityUtc < activeSince) state.LiveCheckpoints.Remove(pair.Key);
        if (state.Files.Count > _reportFiles.Count)
            foreach (var pair in state.Files)
                if (!pair.Value.TryGetTarget(out _)) state.Files.Remove(pair.Key);
        var files=EnumerateFiles().Where(file => file.LastWriteTimeUtc >= modifiedSince).ToArray();
        var resumed=new Dictionary<string,FileRead>(StringComparer.OrdinalIgnoreCase);
        var ready=await PreloadAsync(files,cacheDirectory,state,since,resumed,cancellationToken).ConfigureAwait(false);
        foreach (var info in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = info.FullName;
            try
            {
                var length = info.Length;
                var modified = info.LastWriteTimeUtc;
                _reportFiles.TryGetValue(file, out var previous);
                if (sameRange && previous is { Stable: true } && previous.Data.Length == length && previous.Data.Modified == modified)
                {
                    reportFiles.Add(file, previous);
                    continue;
                }

                unchanged = false;
                var cachePath = cacheDirectory is null ? null :
                    Path.Combine(cacheDirectory, Path.GetRelativePath(_codexHome, file) + ".json.gz");
                CachedSession? parsed = null;
                if (state.Files.TryGetValue(file, out var live)) live.TryGetTarget(out parsed);
                var projected=false;
                if(parsed is null && ready is not null && ready.Remove(file,out parsed))projected=!includeQuotaSnapshots;
                if (parsed is null && cachePath is not null && (!sameRange || previous is null) &&
                    !(state.LiveCheckpoints.TryGetValue(file,out var active) && active.Parser.Since<=since))
                    parsed = await ReadStoredSessionAsync(cachePath, state.ReadOptions, cancellationToken).ConfigureAwait(false);
                var stable = parsed is not null && parsed.Length == length && parsed.Modified == modified && parsed.Since <= since;
                if (!stable)
                {
                    var earliest = previous?.Data.Since ?? since;
                    if (parsed is not null && parsed.Since < earliest) earliest = parsed.Since;
                    var parseSince = earliest < since ? earliest : since;
                    state.LiveCheckpoints.Remove(file, out var checkpoint);
                    // Windows can defer LastWriteTime until the writer closes its handle. Observed
                    // growth is also live activity. ReadFileAsync still verifies identity and boundary.
                    var priorLength = previous?.Data.Length ?? parsed?.Length;
                    var track = modified >= activeSince || checkpoint is not null || priorLength < length;
                    var result = resumed.Remove(file,out var prepared) ? prepared :
                        await ReadFileAsync(info, parseSince, checkpoint, track, cachePath, cancellationToken).ConfigureAwait(false);
                    projected=false;
                    if(!result.Success)Incomplete=true;
                    parsed = result.Data;
                    if (result.Checkpoint is { } next) state.LiveCheckpoints[file] = next;
                    info.Refresh();
                    stable = result.Success && info.Exists && info.Length == length && info.LastWriteTimeUtc == modified;
                    // With a durable parser checkpoint, repeated live appends do not
                    // need to recompress the entire session on every tool event.
                    if (stable && cachePath is not null && (result.Checkpoint is not {SavedOffset:>0} saved ||
                        !parsed.Running || DateTime.UtcNow-saved.LastCacheWrite>=TimeSpan.FromMinutes(1)))
                    {
                        await StoreSessionAsync(cachePath, parsed, cancellationToken).ConfigureAwait(false);
                        if(result.Checkpoint is {} written)state.LiveCheckpoints[file]=written with {LastCacheWrite=DateTime.UtcNow};
                    }
                }
                var data = parsed!;
                // Share a completed parse while another reader needs it, without retaining old history.
                if (stable && !projected)
                {
                    if (live is null) state.Files[file] = new(data);
                    else live.SetTarget(data);
                }
                // The tray needs only tokens and activity. Strip quotas from its private
                // view after writing/sharing the full parse, never from the shared cache.
                if (!includeQuotaSnapshots && data.Quotas.Count > 0) data = data with { Quotas = [] };
                if (data.Since < since)
                {
                    var rowsInRange = InRange(data.Rows, row => row.Timestamp, since);
                    var sessionsInRange = InRange(data.Sessions, session => session.StartedAt, since);
                    var quotasInRange = InRange(data.Quotas, quota => quota.CapturedAt, since);
                    if (rowsInRange != data.Rows || sessionsInRange != data.Sessions || quotasInRange != data.Quotas)
                    {
                        // Keep only the records this reader needs. Older records stay in the disk cache.
                        data = data with { Rows = rowsInRange, Sessions = sessionsInRange, Quotas = quotasInRange };
                    }
                }
                reportFiles.Add(file, new(data, stable));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Incomplete=true;
                state.Files.Remove(file);
                unchanged = false;
            }
        }

        if (_lastReport is not null && unchanged && reportFiles.Count == _reportFiles.Count) return _lastReport;
        if(!includeQuotaSnapshots && monitorStartedAt is {} started)
        {
            // The widget displays today's totals. Keep the entire time range of
            // any overlapping turn across ALL files, including its child threads.
            // Full history and budget readers still see the unprojected disk data.
            var floor=CodexGuardian.Core.ForecastingV2.BeijingClock.Midnight(DateTimeOffset.UtcNow).AddMinutes(-5);
            if(started<floor)floor=started;
            foreach(var file in reportFiles.Values)
                foreach(var session in file.Data.Sessions)
                    if(session.StartedAt<floor && (session.EndedAt is null || session.EndedAt>=started))
                        floor=session.StartedAt;
            if(floor<since)floor=since;
            if(sameRange && floor<_residentFloor)
            {
                // A late log can reveal an earlier start. Recover the missing
                // interval from disk instead of trusting previously trimmed data.
                _lastReport=null;
                _reportFiles.Clear();
                _residentFloor=default;
                return await ReadCoreAsync(since,cacheDirectory,state,cancellationToken).ConfigureAwait(false);
            }
            foreach(var pair in reportFiles)
            {
                if(sameRange && floor==_residentFloor && _reportFiles.TryGetValue(pair.Key,out var priorFile) &&
                    ReferenceEquals(priorFile,pair.Value))continue;
                var data=pair.Value.Data;
                var rows=InRange(data.Rows,row=>row.Timestamp,floor);
                var sessionsKept=data.Sessions.Where(s=>s.EndedAt is null || s.EndedAt>=started).ToArray();
                var latest=data.Rows.Where(r=>ModelIdentity.IsUserFacing(r.Model)).MaxBy(r=>r.Timestamp);
                var model=latest is null ? pair.Value.LastModel : new ModelSelection(data.Id,latest.Model,latest.Effort,latest.Timestamp);
                reportFiles[pair.Key]=new(data with {Rows=rows,Sessions=sessionsKept,Context=null},
                    pair.Value.Stable,model);
            }
            _fallbackModel=reportFiles.Values.Select(f=>f.LastModel).OfType<ModelSelection>().MaxBy(m=>m.At)?.Model;
            _residentFloor=floor;
        }
        var records = reportFiles.Values.Select(file => file.Data);
        // A growing tool log may change only activity. Compare the changed files before
        // allocating a response-ID dictionary for the entire retained history.
        var sameRows = sameRange && _lastReport is not null && reportFiles.Count == _reportFiles.Count;
        var sameQuotas = reportFiles.Count == _reportFiles.Count;
        using var prior = _reportFiles.GetEnumerator();
        foreach (var pair in reportFiles)
        {
            if (!sameRows && !sameQuotas) break;
            if (!prior.MoveNext() || !StringComparer.OrdinalIgnoreCase.Equals(pair.Key, prior.Current.Key))
            {
                sameRows = sameQuotas = false;
                break;
            }
            if (ReferenceEquals(pair.Value, prior.Current.Value)) continue;
            var before = prior.Current.Value.Data;
            var after = pair.Value.Data;
            sameRows = sameRows && (ReferenceEquals(before.Rows, after.Rows) || before.Rows.SequenceEqual(after.Rows));
            sameQuotas = sameQuotas && (ReferenceEquals(before.Quotas, after.Quotas) || before.Quotas.SequenceEqual(after.Quotas));
        }
        var running = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var contexts = new Dictionary<string, ConversationContextSnapshot>(StringComparer.Ordinal);
        var sessions = new List<CodexWorkSession>();
        foreach(var parsed in records)
        {
            foreach(var session in parsed.Sessions)
                if(session.StartedAt>=since) sessions.Add(session);
            if (parsed.Running) running[parsed.Id] = parsed.ActivityAt;
            if (parsed.Context is { } context && (!contexts.TryGetValue(parsed.Id, out var priorContext) || context.ObservedAt > priorContext.ObservedAt))
                contexts[parsed.Id] = context;
        }
        RunningSessions = running;
        LatestModelSelection=records.Where(f=>f.Selection is not null && ModelIdentity.IsUserFacing(f.Selection.Model))
            .Select(f=>f.Selection!).MaxBy(selection=>selection.At);
        var currentSessions = sessions.Distinct().ToArray();
        if (!WorkSessions.SequenceEqual(currentSessions)) WorkSessions = currentSessions;
        ContextStates=contexts;
        if (includeQuotaSnapshots && !sameQuotas)
        {
            if(_scopedHistory is {} old && (old.Account!=CodexAccountScope.Current || !CodexAccountScope.HasSingleAccount))_scopedHistory=null;
            // Stable ordering keeps the original winner at equal timestamps. Equal keys
            // are adjacent, so there is no need for a history-sized timestamp hash set.
            var ordered = records.SelectMany(f => f.Quotas).Order(ByCaptureTime).ToArray();
            var unique = 0;
            foreach (var quota in ordered)
                if (unique == 0 || ordered[unique - 1].CapturedAt != quota.CapturedAt)
                    ordered[unique++] = quota;
            if (unique != ordered.Length) Array.Resize(ref ordered, unique);
            QuotaSnapshots = ordered;
        }
        _reportSince=since;_reportFiles=reportFiles;
        if (sameRows) return _lastReport!;
        var count=records.Sum(file=>file.Rows.Count);
        if(!sameRange && _byResponse.EnsureCapacity(0)>Math.Max(4096,count*2L))
            _byResponse=new(StringComparer.Ordinal);
        _byResponse.EnsureCapacity(count);
        try
        {
            foreach (var parsed in records)
                foreach (var row in parsed.Rows)
                    if(row.Timestamp>=since && (!_byResponse.TryGetValue(row.ResponseId,out var previous) || row.Timestamp>=previous.Timestamp))
                        _byResponse[row.ResponseId]=row;
            if (sameRange && _lastReport is not null && _lastReport.RecordedRows.SequenceEqual(_byResponse.Values)) return _lastReport;
            return _lastReport=new(_byResponse.Values.ToArray());
        }
        finally { _byResponse.Clear(); }
    }

    private static IReadOnlyList<T> InRange<T>(IReadOnlyList<T> records, Func<T, DateTimeOffset> timestamp, DateTimeOffset since)
    {
        for (var i = 0; i < records.Count; i++)
            if (timestamp(records[i]) < since)
                return records.Where(record => timestamp(record) >= since).ToArray();
        return records;
    }

    private async Task<CachedSession?> ReadStoredSessionAsync(string path, JsonSerializerOptions options, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return null;
        try
        {
            await using var file = File.OpenRead(path);
            await using var stream = new GZipStream(file, CompressionMode.Decompress);
            var stored = await JsonSerializer.DeserializeAsync<StoredSession>(stream, options, cancellationToken)
                .ConfigureAwait(false);
            return stored is not null && string.Equals(stored.CodexHome, _codexHome, StringComparison.OrdinalIgnoreCase)
                ? stored.Data : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        { return null; }
    }

    private async Task StoreSessionAsync(string path, CachedSession parsed, CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var stage = path + ".tmp";
            await using (var file = File.Create(stage))
            await using (var stream = new GZipStream(file, CompressionLevel.Fastest))
                await JsonSerializer.SerializeAsync(stream, new StoredSession(_codexHome, parsed), DiskCacheJsonOptions, cancellationToken)
                    .ConfigureAwait(false);
            File.Move(stage, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private IEnumerable<FileInfo> EnumerateFiles()
    {
        var roots = new[]
        {
            Path.Combine(_codexHome, "sessions"),
            Path.Combine(_codexHome, "archived_sessions"),
        };
        foreach (var root in roots.Where(Directory.Exists))
        {
            IEnumerable<FileInfo> files;
            try
            {
                files = new DirectoryInfo(root).EnumerateFiles("*.jsonl*", SearchOption.AllDirectories).Where(file=>file.Name.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase) || file.Name.EndsWith(".jsonl.zst",StringComparison.OrdinalIgnoreCase)).ToArray();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Incomplete=true;
                continue;
            }
            foreach (var info in files) yield return info;
        }
    }

    private sealed record FileRead(CachedSession Data, LogCheckpoint? Checkpoint, bool Success);

    private async Task<FileRead> ReadFileAsync(
        FileInfo file, DateTimeOffset since, LogCheckpoint? checkpoint, bool track, string? cachePath, CancellationToken cancellationToken)
    {
        var length = file.Length;
        var modified = file.LastWriteTimeUtc;
        var created = file.CreationTimeUtc;
        var path = file.FullName;
        SessionParser? parser = null;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var decompressed = path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase)
                ? new ZstdSharp.DecompressionStream(stream, leaveOpen: true) : null;
            if (decompressed is null && checkpoint is not null && checkpoint.Parser.Since <= since &&
                checkpoint.Created == created && stream.Length >= checkpoint.Offset &&
                (length > checkpoint.ObservedLength || length == checkpoint.ObservedLength && modified == checkpoint.Modified))
            {
                // Confirm the last complete record boundary still matches before treating a changed file as an append.
                var currentBoundary = await ReadBoundaryAsync(stream, checkpoint.Offset, cancellationToken).ConfigureAwait(false);
                if (currentBoundary.AsSpan().SequenceEqual(checkpoint.Boundary)) parser = checkpoint.Parser;
                else stream.Position = 0;
            }

            var resumePath=track && decompressed is null && length>=ResumeInterval && cachePath is not null
                ? cachePath+".resume" : null;
            var savedOffset=parser is null ? 0 : checkpoint!.SavedOffset;
            var lastCacheWrite=parser is null ? DateTime.MinValue : checkpoint!.LastCacheWrite;
            if(parser is null && resumePath is not null)
            {
                parser=await TryResumeAsync(resumePath,stream,file,since,cancellationToken).ConfigureAwait(false);
                savedOffset=stream.Position;
                // Reopening a live log should not recompress a recent cache.
                if(parser is not null && cachePath is not null && File.Exists(cachePath))
                    lastCacheWrite=File.GetLastWriteTimeUtc(cachePath);
            }
            if(parser is null)
            {
                // A new session already needs a scan from byte zero. Save one
                // checkpoint for all views, even if the seven-day reader wins
                // the race. The merge still projects the requested interval.
                var floor=cachePath is null ? since : _defaultHome
                    ? new CodexGuardian.Storage.TokenUsageVisibilityStore().ReadCutoff()
                    : DateTimeOffset.MinValue;
                parser=new SessionParser(path,floor<since ? floor : since);
            }
            using var reader = new TokenUsageJsonlReader(decompressed is null ? stream : decompressed);
            var incompleteRecordApplied = false;
            while (await reader.ReadLineBytesAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                var applied = parser.AcceptLine(line);
                if (reader.LineTerminated) continue;
                // A valid final record without a newline still contributes to this result.
                // An incomplete record is revisited from its start when the writer finishes it.
                incompleteRecordApplied = applied;
                break;
            }
            LogCheckpoint? next = null;
            if (track && decompressed is null && !incompleteRecordApplied && reader.CompletedOffset > 0)
            {
                var boundary = await ReadBoundaryAsync(stream, reader.CompletedOffset, cancellationToken).ConfigureAwait(false);
                // Avoid rescanning tens of MB every time the short-lived panel
                // restarts. Throttle writes during a burst on the same reader.
                var growth=reader.CompletedOffset-savedOffset;
                if(resumePath is not null && (savedOffset==0 || growth>=64L*1024*1024 ||
                    growth>=ResumeInterval && (checkpoint is null || DateTime.UtcNow-lastCacheWrite>=TimeSpan.FromMinutes(1))))
                {
                    if(await SaveResumeAsync(resumePath,stream,file,parser,reader.CompletedOffset,cancellationToken).ConfigureAwait(false))
                        savedOffset=reader.CompletedOffset;
                }
                next = new(parser, length, created, modified, reader.CompletedOffset, boundary, DateTime.UtcNow,savedOffset,lastCacheWrite);
            }
            return new(parser.Snapshot(length, modified), next, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ZstdSharp.ZstdException)
        {
            return new(new(length, modified, since, [], Path.GetFileNameWithoutExtension(path), false,
                DateTimeOffset.MinValue, [], [], null, null), null, false);
        }
    }

    private static async Task<byte[]> ReadBoundaryAsync(Stream stream, long offset, CancellationToken cancellationToken)
    {
        var boundary = new byte[Math.Min(256L, offset)];
        stream.Position = offset - boundary.Length;
        await stream.ReadExactlyAsync(boundary, cancellationToken).ConfigureAwait(false);
        return boundary;
    }

    private sealed class SessionParser(string path, DateTimeOffset since)
    {
        [JsonConstructor]
        private SessionParser() : this(string.Empty, default) { }
        [JsonInclude] public DateTimeOffset Since {get;private set;} = since;
        [JsonInclude] private List<TokenUsageRow> rows = [];
        [JsonInclude] private List<QuotaSnapshot> quotas = [];
        private WeakReference<IReadOnlyList<TokenUsageRow>>? resolvedRows;
        [JsonInclude] private string? taskLabel;
        [JsonInclude] private long? contextWindow;
        [JsonInclude] private long? compactLimit;
        [JsonInclude] private string compactScope = "total";
        [JsonInclude] private ConversationContextSnapshot? context;
        [JsonInclude] private int compactions;
        [JsonInclude] private DateTimeOffset? lastCompacted;
        [JsonInclude] private List<(string TurnId, TokenUsageRow Row)> legacyRows = [];
        [JsonInclude] private string turnId = string.Empty;
        [JsonInclude] private string rootTurnId=string.Empty;
        [JsonInclude] private ModelSelection? selection;
        [JsonInclude] private Dictionary<string, (string Model, string Effort, string Root, string? ServiceTier)> turns = new();
        [JsonInclude] private Dictionary<string, string> returnedModels = new(StringComparer.Ordinal);
        [JsonInclude] private Dictionary<string, string> returnedTiers = new(StringComparer.Ordinal);
        [JsonInclude] private TokenUsageCounters? previousTotal;
        [JsonInclude] private DateTimeOffset? firstModern;
        [JsonInclude] private string sessionId = Path.GetFileNameWithoutExtension(path);
        [JsonInclude] private bool hasSessionMetadata;
        [JsonInclude] private string cwd = string.Empty;
        [JsonInclude] private bool running;
        [JsonInclude] private DateTimeOffset? workStarted;
        [JsonInclude] private string? workTurnId;
        [JsonInclude] private List<CodexWorkSession> sessions = [];
        [JsonInclude] private Dictionary<string, DateTimeOffset> toolStarts = new(StringComparer.Ordinal);
        [JsonInclude] private List<RecordedToolWait> toolWaits = [];
        [JsonInclude] private DateTimeOffset activityAt = DateTimeOffset.MinValue;
        [JsonInclude] private string model = "unknown";
        [JsonInclude] private bool isSubagent;
        [JsonInclude] private bool inheritsHistory;
        [JsonInclude] private bool hasStartedTask;
        [JsonInclude] private string effort = "unknown";
        [JsonInclude] private string? serviceTier;

        public bool AcceptLine(ReadOnlyMemory<byte> line)
        {
            var applied = false;
            var bytes=line.Span;
            if (bytes.IndexOf("\"type\""u8)<0) return applied;
            if(bytes.IndexOf("event_msg"u8)<0 && bytes.IndexOf("response_item"u8)<0 &&
                bytes.IndexOf("token_usage_record"u8)<0 && bytes.IndexOf("session_meta"u8)<0 &&
                bytes.IndexOf("turn_context"u8)<0 && bytes.IndexOf("response."u8)<0 && bytes.IndexOf("compacted"u8)<0)return applied;
            try
            {
                using var document = JsonDocument.Parse(line);
                applied = true;
                var root = document.RootElement;
                if (!root.TryGetProperty("type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String)
                    return applied;
                var type = typeElement.GetString();
                if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object)
                    return applied;
            
                if(type=="compacted" || type=="event_msg" && ReadString(payload,"type")=="context_compacted")
                {
                    var compactedAt=ReadTimestamp(root);
                    if(compactedAt is { } at){compactions++;lastCompacted=at;context=new(sessionId,model,at,null,contextWindow,compactLimit,compactScope,compactions,at);}
                    return applied;
                }
                if(payload.TryGetProperty("rate_limits",out var limits) && limits.ValueKind==JsonValueKind.Object &&
                    (ReadString(limits,"limit_id") is null or "codex") && SessionRateLimitParser.TryParse(line,DateTimeOffset.UtcNow,out var quota) && quota!.CapturedAt>=Since)
                    quotas.Add(quota);
                if (type == "session_meta")
                {
                    // Forked history can repeat the parent's header; the first header owns this file.
                    if (hasSessionMetadata) return applied;
                    hasSessionMetadata = true;
                    // Child threads share session_id with their owner; id identifies this thread.
                    sessionId = ReadString(payload, "id") ?? ReadString(payload, "session_id") ?? sessionId;
                    cwd = ReadString(payload, "cwd") ?? cwd;
                    taskLabel = null;
                    model=ReadString(payload,"model")??model;
                    inheritsHistory=ReadString(payload,"parent_thread_id") is not null || ReadString(payload,"forked_from_id") is not null;
                    isSubagent=payload.TryGetProperty("source",out var source) && source.ValueKind==JsonValueKind.Object && source.TryGetProperty("subagent",out _);
                    effort=ReadEffort(payload)??effort;
                    serviceTier=ReadServiceTier(payload)??serviceTier;
                    return applied;
                }
                var response=payload;
                if(payload.TryGetProperty("response",out var nestedResponse) && nestedResponse.ValueKind==JsonValueKind.Object)response=nestedResponse;
                if((ReadString(response,"object")=="response" || type is "response.created" or "response.completed") && ReadString(response,"id") is { } returnedId)
                {
                    resolvedRows = null;
                    if(ReadString(response,"model") is { } returnedModel)returnedModels[returnedId]=returnedModel;
                    if(ReadServiceTier(response) is { } returnedTier)returnedTiers[returnedId]=returnedTier;
                }
                if(type=="response_item" && running && ReadTimestamp(root) is { } itemAt && ReadString(payload,"call_id") is { } call)
                {
                    activityAt=itemAt;
                    var itemType=ReadString(payload,"type");
                    if(itemType is "function_call" or "custom_tool_call")toolStarts[call]=itemAt;
                    else if(itemType is "function_call_output" or "custom_tool_call_output" && toolStarts.Remove(call,out var toolAt) && itemAt>=toolAt)toolWaits.Add(new(toolAt,itemAt));
                    return applied;
                }
                if (type == "event_msg")
                {
                    var eventType = ReadString(payload,"type");
                    if (eventType is "task_started" or "item_completed" or "token_count") activityAt = ReadTimestamp(root) ?? activityAt;
                    if (eventType == "task_started")
                    {
                        hasStartedTask=true;running=true;workStarted=DateTimeOffset.TryParse(ReadString(payload,"started_at"),System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var recordedStart) ? recordedStart : ReadTimestamp(root);
                        workTurnId=ReadString(payload,"turn_id");toolStarts.Clear();toolWaits.Clear();
                    }
                    else if (eventType is "task_complete" or "turn_aborted" or "task_failed")
                    {
                        running=false;
                        var finish=DateTimeOffset.TryParse(ReadString(payload,"completed_at"),System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var recordedEnd) ? recordedEnd : ReadTimestamp(root);
                        if(workStarted is { } start && start>=Since && finish is { } end && end>=start)
                            sessions.Add(new(sessionId,start,end,workTurnId,eventType){DurationMilliseconds=ReadMilliseconds(payload,"duration_ms"),TimeToFirstTokenMilliseconds=ReadMilliseconds(payload,"time_to_first_token_ms"),ToolWaits=toolWaits.ToArray()});
                        workStarted=null;toolStarts.Clear();toolWaits.Clear();
                    }
                }
                if (type == "turn_context")
                {
                    resolvedRows = null;
                    compactLimit=payload.TryGetProperty("model_auto_compact_token_limit",out var recordedLimit) && recordedLimit.TryGetInt64(out var limitValue) ? limitValue : compactLimit;
                    compactScope=ReadString(payload,"model_auto_compact_token_limit_scope")??compactScope;
                    turnId = ReadString(payload, "turn_id") ?? string.Empty;
                    rootTurnId=ReadString(payload,"root_turn_id")??turnId;
                    if(running && workTurnId is null)workTurnId=turnId;
                    model = ReadString(payload, "model") ?? model;
                    effort = ReadEffort(payload) ?? "unknown";
                    serviceTier=ReadServiceTier(payload);
                    turns[turnId]=(model,effort,rootTurnId,serviceTier);
                    if(!isSubagent && ReadTimestamp(root) is { } selectedAt)selection=new(sessionId,ModelIdentity.Normalize(model),effort,selectedAt){ServiceTier=serviceTier};
                    if (ReadString(payload, "cwd") is { } directory && directory != cwd)
                    {
                        cwd = directory;
                        taskLabel = null;
                    }
                    return applied;
                }
                if (type == "event_msg" && ReadString(payload, "type") == "token_count" &&
                    payload.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object &&
                    info.TryGetProperty("total_token_usage", out var totalElement) && totalElement.ValueKind == JsonValueKind.Object)
                {
                    contextWindow=info.TryGetProperty("model_context_window",out var capacity) && capacity.TryGetInt64(out var size) ? size : contextWindow;
                    var total = ReadUsage(totalElement);
                    var last = info.TryGetProperty("last_token_usage", out var lastElement) && lastElement.ValueKind == JsonValueKind.Object
                        ? ReadUsage(lastElement) : total;
                    var inheritedBaseline=previousTotal is null && inheritsHistory && !hasStartedTask;
                    var delta = previousTotal is null || total.TotalTokens < previousTotal.TotalTokens
                        ? last : Difference(total, previousTotal);
                    var contextAt=ReadTimestamp(root);
                    if(contextAt is { } atContext && info.TryGetProperty("last_token_usage",out var contextUsage) && contextUsage.ValueKind==JsonValueKind.Object)
                        context=new(sessionId,model,atContext,last.TotalTokens,contextWindow,compactLimit,compactScope,compactions,lastCompacted);
                    var changed = previousTotal is null || total.TotalTokens != previousTotal.TotalTokens;
                    previousTotal = total;
                    var at = contextAt;
                    if (!inheritedBaseline && changed && delta.TotalTokens > 0 && at >= Since)
                    {
                        resolvedRows = null;
                        legacyRows.Add((turnId, new(at!.Value, sessionId, taskLabel ??= FormatTaskLabel(cwd, sessionId), model, effort,
                            $"legacy:{sessionId}:{at.Value.ToUnixTimeMilliseconds()}:{total.TotalTokens}", delta,turnId){RecordOrdinal=root.TryGetProperty("ordinal",out var legacyOrdinal) && legacyOrdinal.TryGetInt64(out var legacyOrder) ? legacyOrder : null,InputContextTokens=last.InputTokens,ModelContextWindow=contextWindow,RootTurnId=rootTurnId,ServiceTier=ReadServiceTier(payload)??ReadServiceTier(info)??serviceTier}));
                    }
                    return applied;
                }
                if (type != "token_usage_record" ||
                    !payload.TryGetProperty("usage", out var usageElement) ||
                    usageElement.ValueKind != JsonValueKind.Object)
                    return applied;
            
                var timestamp = ReadTimestamp(root);
                if (timestamp is not null)
                {
                    resolvedRows = null;
                    activityAt=timestamp.Value;
                    firstModern = firstModern is null || timestamp < firstModern ? timestamp : firstModern;
                }
                if (timestamp is null || timestamp < Since) return applied;
                var usage = ReadUsage(usageElement);
                if (usage.TotalTokens <= 0) return applied;
                var responseId = ReadString(payload, "response_id") ??
                    $"{sessionId}:{ReadString(payload, "turn_id") ?? timestamp.Value.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)}:{usage.TotalTokens}";
                var recordedTurnId=ReadString(payload,"turn_id")??turnId;
                if (recordedTurnId == turnId) recordedTurnId = turnId;
                rows.Add(new(
                    timestamp.Value,
                    sessionId,
                    taskLabel ??= FormatTaskLabel(cwd, sessionId),
                    ReadString(payload,"model")??model,
                    ReadEffort(payload) ?? (recordedTurnId==turnId ? effort : "unknown"),
                    responseId,
                    usage,recordedTurnId){RecordOrdinal=root.TryGetProperty("ordinal",out var ordinal) && ordinal.TryGetInt64(out var order) ? order : null,InputContextTokens=usage.InputTokens,ModelContextWindow=contextWindow,RootTurnId=ReadString(payload,"root_turn_id")??(recordedTurnId==turnId ? rootTurnId : null),ServiceTier=ReadServiceTier(payload)??(recordedTurnId==turnId ? serviceTier : null),RequestedModel=model=="unknown" ? null : model});
            }
            catch (Exception error) when(error is JsonException or InvalidOperationException)
            {
                // A partially written live JSONL line is ignored until the next refresh.
            }
            return applied;
        }

        private List<TokenUsageRow> ReconcileRows()
        {
            // Reconcile revisions before matching legacy mirrors; a response update is not another call.
            var latest = new Dictionary<string,TokenUsageRow>(rows.Count,StringComparer.Ordinal);
            foreach(var row in rows)
                if(!latest.TryGetValue(row.ResponseId,out var old) || row.Timestamp>=old.Timestamp)
                    latest[row.ResponseId]=row;
            var reconciled=latest.Values.OrderBy(row=>row.Timestamp).ToList();
            var legacyByTurn=legacyRows.ToLookup(item=>(string?)item.TurnId);
            // Enrich a totals-only modern record only when one legacy record matches the same turn and exact total.
            for(var i=0;i<reconciled.Count;i++)
            {
                var row=reconciled[i];
                var requested = row.RequestedModel;
                var effective = row.Model;
                var tier = row.ServiceTier;
                var root = row.RootTurnId;
                var level = row.Effort;
                if(row.TurnId is {Length:>0} id && turns.TryGetValue(id,out var turn))
                {
                    requested = turn.Model;
                    if (effective == "unknown") effective = turn.Model;
                    if (level == "unknown") level = turn.Effort;
                    tier ??= turn.ServiceTier;
                    root ??= turn.Root;
                }
                var returned = returnedModels.GetValueOrDefault(row.ResponseId);
                effective = returned ?? effective;
                tier = returnedTiers.GetValueOrDefault(row.ResponseId) ?? tier;
                if (requested != row.RequestedModel || effective != row.Model || tier != row.ServiceTier ||
                    root != row.RootTurnId || level != row.Effort || returned != row.ReturnedModel)
                    reconciled[i]=row=row with {RequestedModel=requested, Model=effective, ServiceTier=tier,
                        RootTurnId=root, Effort=level, ReturnedModel=returned};
                if(row.Usage.InputTokens+row.Usage.OutputTokens==row.Usage.TotalTokens)continue;
                var candidates=legacyByTurn[row.TurnId].Where(item=>item.Row.Usage.TotalTokens==row.Usage.TotalTokens &&
                    Math.Abs((item.Row.Timestamp-row.Timestamp).TotalSeconds)<=60 && item.Row.Usage.InputTokens+item.Row.Usage.OutputTokens==item.Row.Usage.TotalTokens).ToArray();
                if(candidates.Length==1)reconciled[i]=row with {Usage=candidates[0].Row.Usage,InputContextTokens=candidates[0].Row.InputContextTokens,ModelContextWindow=candidates[0].Row.ModelContextWindow};
            }
            var mirrored=new HashSet<string>(StringComparer.Ordinal);
            var modernByTurn=reconciled.ToLookup(row=>row.TurnId);
            foreach(var group in legacyByTurn.Where(group=>!string.IsNullOrEmpty(group.Key)))
            {
                var modern=modernByTurn[group.Key].ToArray();if(modern.Length==0)continue;
                var latestMirror=modern.Max(row=>row.Timestamp).AddMinutes(1);
                var amount=modern.Sum(row=>row.Usage.TotalTokens);var prefix=new List<TokenUsageRow>();long sum=0;var covered=false;
                foreach(var item in group.OrderBy(item=>item.Row.Timestamp))
                {
                    sum+=item.Row.Usage.TotalTokens;prefix.Add(item.Row);
                    if(sum==amount && item.Row.Timestamp<=latestMirror)
                    {foreach(var row in prefix)mirrored.Add(row.ResponseId);covered=true;break;}
                    if(sum>amount)break;
                }
                if(covered)continue;
                var unmatched=modern.ToList();
                foreach(var item in group)
                {
                    var match=unmatched.FindIndex(row=>row.Usage.TotalTokens==item.Row.Usage.TotalTokens && Math.Abs((row.Timestamp-item.Row.Timestamp).TotalSeconds)<=60);
                    if(match>=0){mirrored.Add(item.Row.ResponseId);unmatched.RemoveAt(match);}
                }
            }
            reconciled.AddRange(legacyRows.Where(item=>!mirrored.Contains(item.Row.ResponseId) &&
                (!string.IsNullOrEmpty(item.TurnId) || firstModern is null || item.Row.Timestamp<firstModern)).Select(item=>item.Row));
            return reconciled;
        }

        public CachedSession Snapshot(long length, DateTime modified)
        {
            if (resolvedRows is null || !resolvedRows.TryGetTarget(out var reconciled))
            {
                reconciled = ReconcileRows();
                resolvedRows = new(reconciled);
            }
            var includeOpen = workStarted is { } open && open >= Since;
            var visibleSessions = new CodexWorkSession[sessions.Count + (includeOpen ? 1 : 0)];
            sessions.CopyTo(visibleSessions);
            if (includeOpen)
                visibleSessions[^1] = new(sessionId, workStarted!.Value, null, workTurnId) { ToolWaits = toolWaits.ToArray() };
            return new(length, modified, Since, reconciled, sessionId, running, activityAt,
                visibleSessions, quotas.ToArray(), context, selection);
        }
    }

    private static double? ReadMilliseconds(JsonElement payload,string key)=>payload.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.Number && value.TryGetDouble(out var number) ? number : null;
    private static string? ReadEffort(JsonElement payload)
    {
        static string? Value(JsonElement element,string name) => ReadString(element,name) is { } text && !string.IsNullOrWhiteSpace(text) && text!="unknown" ? text.Trim().ToLowerInvariant() : null;
        var direct=Value(payload,"reasoning_effort")??Value(payload,"effort");
        if(direct is not null)return direct;
        if(payload.TryGetProperty("reasoning",out var reasoning) && reasoning.ValueKind==JsonValueKind.Object && Value(reasoning,"effort") is { } effort)return effort;
        return payload.TryGetProperty("collaboration_mode",out var mode) && mode.ValueKind==JsonValueKind.Object &&
            mode.TryGetProperty("settings",out var settings) && settings.ValueKind==JsonValueKind.Object ? Value(settings,"reasoning_effort") : null;
    }

    private static string? ReadServiceTier(JsonElement payload)
    {
        var direct=ReadString(payload,"service_tier")??ReadString(payload,"serviceTier");
        if(direct is not null)return CodexSpeedMode.Normalize(direct);
        return payload.TryGetProperty("collaboration_mode",out var mode) && mode.ValueKind==JsonValueKind.Object && mode.TryGetProperty("settings",out var settings) && settings.ValueKind==JsonValueKind.Object
            ? CodexSpeedMode.Normalize(ReadString(settings,"service_tier")??ReadString(settings,"serviceTier")) : null;
    }

    private sealed record ScopedHistory(string Account, IReadOnlyList<QuotaSnapshot> Source, IReadOnlyList<QuotaHistoryEntry> Entries);
    private volatile ScopedHistory? _scopedHistory;

    public IReadOnlyList<QuotaHistoryEntry> QuotaHistoryFor(string? scope)
    {
        if(!includeQuotaSnapshots || !CodexAccountScope.HasSingleAccount || scope!=CodexAccountScope.Current || scope is null or "signed-out")return [];
        var snapshots = QuotaSnapshots;
        if (_scopedHistory is { } previous && previous.Account == scope && ReferenceEquals(previous.Source,snapshots))
            return previous.Entries;
        var old=_scopedHistory;
        var entries=new QuotaHistoryEntry[snapshots.Count];
        for(int i=0;i<entries.Length;i++)
        {
            var q=snapshots[i];
            entries[i]=old?.Account==scope && i<old.Source.Count && ReferenceEquals(old.Source[i],q)
                ? old.Entries[i]
                : new(q.CapturedAt,q.FiveHour?.RemainingPercent,q.Weekly?.RemainingPercent,q.FiveHour?.ResetsAt,
                    q.Weekly?.ResetsAt,q.Source,q.FiveHourObservedAt,q.WeeklyObservedAt,q.Buckets,AccountScope:scope);
        }
        var result = Array.AsReadOnly(entries);
        _scopedHistory = new(scope,snapshots,result);
        return result;
    }

    private static TokenUsageCounters Difference(TokenUsageCounters total, TokenUsageCounters previous) => new(
        Math.Max(0, total.InputTokens - previous.InputTokens),
        Math.Max(0, total.CachedInputTokens - previous.CachedInputTokens),
        Math.Max(0, total.CacheWriteInputTokens - previous.CacheWriteInputTokens),
        Math.Max(0, total.OutputTokens - previous.OutputTokens),
        Math.Max(0, total.ReasoningOutputTokens - previous.ReasoningOutputTokens),
        Math.Max(0, total.TotalTokens - previous.TotalTokens));

    private static TokenUsageCounters ReadUsage(JsonElement usage) => new(
        ReadInt64(usage, "input_tokens"),
        ReadInt64(usage, "cached_input_tokens"),
        ReadInt64(usage, "cache_write_input_tokens"),
        ReadInt64(usage, "output_tokens"),
        ReadInt64(usage, "reasoning_output_tokens"),
        ReadInt64(usage, "total_tokens"));

    private static long ReadInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? Math.Max(0, number) : 0;

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTimeOffset? ReadTimestamp(JsonElement root) =>
        root.TryGetProperty("timestamp", out var timestamp) &&
        timestamp.ValueKind == JsonValueKind.String &&
        DateTimeOffset.TryParse(timestamp.GetString(), out var parsed)
            ? parsed
            : null;

    private static string FormatTaskLabel(string cwd, string sessionId)
    {
        var project = string.IsNullOrWhiteSpace(cwd)
            ? "Codex"
            : Path.GetFileName(cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var shortId = sessionId.Length <= 8 ? sessionId : sessionId[..8];
        return $"{project} · {shortId}";
    }

    private static string ResolveCodexHome()
    {
        var configured = Environment.GetEnvironmentVariable("CODEX_HOME");
        var userProfile = Environment.GetEnvironmentVariable("USERPROFILE") ??
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(userProfile, ".codex")
            : Path.GetFullPath(configured.Split(',')[0].Trim());
    }
}



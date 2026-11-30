using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyLibrarian.Infrastructure.Gutenberg;

internal sealed partial class GutenbergCatalogSynchronizer(
    AppDbContext database,
    HttpClient httpClient,
    IOptions<GutenbergCatalogOptions> options,
    TimeProvider timeProvider,
    ILogger<GutenbergCatalogSynchronizer> logger) : IGutenbergCatalogSynchronizer
{
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace DcTerms = "http://purl.org/dc/terms/";
    private static readonly XNamespace PgTerms = "http://www.gutenberg.org/2009/pgterms/";

    public async Task<GutenbergCatalogSyncResult> SynchronizeAsync(CancellationToken cancellationToken)
    {
        var maximumAttempts = options.Value.ImportMaxAttempts;
        for (var attempt = 1; attempt <= maximumAttempts; attempt++)
        {
            try
            {
                return await SynchronizeOnceAsync(cancellationToken);
            }
            catch (RetryableCatalogImportException exception) when (attempt < maximumAttempts)
            {
                database.ChangeTracker.Clear();
                var state = await GetOrCreateStateAsync(CancellationToken.None);
                state.Status = "Retrying";
                state.ProgressMessage = "Retrying the catalogue refresh after a temporary download error.";
                state.FailureMessage = $"Attempt {attempt} of {maximumAttempts} failed: {exception.Message} Retrying automatically.";
                await database.SaveChangesAsync(CancellationToken.None);
                LogImportRetrying(attempt, maximumAttempts, exception);
                await Task.Delay(options.Value.ImportRetryDelay, cancellationToken);
            }
            catch (RetryableCatalogImportException exception)
            {
                database.ChangeTracker.Clear();
                var state = await GetOrCreateStateAsync(CancellationToken.None);
                return new GutenbergCatalogSyncResult(false, GutenbergCatalogRepository.ToStatus(state, null), exception.Message);
            }
        }

        throw new InvalidOperationException("The Project Gutenberg catalogue import retry loop completed unexpectedly.");
    }

    public async Task<GutenbergCatalogSyncResult> SynchronizeIncrementalAsync(CancellationToken cancellationToken)
    {
        var state = await GetOrCreateStateAsync(cancellationToken);
        if (RequiresFullReconciliation(state))
        {
            return await SynchronizeAsync(cancellationToken);
        }

        var startedAt = timeProvider.GetUtcNow();
        state.LastAttemptUtc = startedAt;
        state.Status = "CheckingUpdates";
        state.FailureMessage = null;
        state.DownloadedBytes = 0;
        state.LastArchiveSizeBytes = null;
        state.SourceHost = null;
        state.ProgressMessage = "Checking the daily new-and-updated-books feed.";
        ResetImportProgress(state, startedAt);
        await database.SaveChangesAsync(cancellationToken);

        try
        {
            var updates = await DownloadRecentUpdatesAsync(cancellationToken);
            if (updates is null)
            {
                // A feed older than the window it has to cover cannot show that
                // the catalogue is current. The archive may still be newer.
                return await SynchronizeAsync(cancellationToken);
            }

            var generationId = state.ActiveGenerationId!.Value;
            var books = new List<GutenbergCatalogBookEntity>(updates.Count);
            // Start each record at the source that last answered, so a source
            // that is down is probed once rather than once per updated book.
            var rdfSourceIndex = 0;
            foreach (var gutenbergId in updates)
            {
                state.ProgressMessage = $"Downloading updated book records: {books.Count:N0} of {updates.Count:N0} checked.";
                var rdfSource = await GetFromSourcesAsync(
                    CreateRdfUris(gutenbergId),
                    HttpCompletionOption.ResponseHeadersRead,
                    rdfSourceIndex,
                    cancellationToken);
                rdfSourceIndex = rdfSource.SourceIndex;
                using var response = rdfSource.Response;
                await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var rdf = new MemoryStream();
                await GutenbergCatalogDownload.CopyAsync(body, rdf, timeProvider, null, cancellationToken);
                rdf.Position = 0;
                var book = ParseBook(rdf, generationId);
                if (book is null || book.GutenbergId != gutenbergId)
                {
                    throw new InvalidDataException($"The RDF record for Project Gutenberg eBook #{gutenbergId} was invalid.");
                }

                books.Add(book);
                state.InProgressBookCount = books.Count;
                state.InProgressFormatCount += book.Formats.Count;
                state.LastProgressUtc = timeProvider.GetUtcNow();
                await database.SaveChangesAsync(cancellationToken);
            }

            state.Status = "Importing";
            state.InProgressBookCount = books.Count;
            state.InProgressFormatCount = books.Sum(book => book.Formats.Count);
            state.LastProgressUtc = timeProvider.GetUtcNow();
            await database.SaveChangesAsync(cancellationToken);
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
            foreach (var book in books)
            {
                var existing = await database.GutenbergCatalogBooks
                    .Include(item => item.People)
                    .Include(item => item.Languages)
                    .Include(item => item.Formats)
                    .SingleOrDefaultAsync(
                        item => item.GenerationId == generationId && item.GutenbergId == book.GutenbergId,
                        cancellationToken);
                if (existing is null)
                {
                    database.GutenbergCatalogBooks.Add(book);
                }
                else if (!string.Equals(existing.SourceFingerprint, book.SourceFingerprint, StringComparison.Ordinal))
                {
                    ApplyUpdate(existing, book);
                }
            }

            await database.SaveChangesAsync(cancellationToken);
            var now = timeProvider.GetUtcNow();
            state.LastSuccessfulIncrementalSyncUtc = now;
            state.BookCount = await database.GutenbergCatalogBooks.CountAsync(
                item => item.GenerationId == generationId,
                cancellationToken);
            state.FormatCount = await database.GutenbergCatalogFormats.CountAsync(
                item => item.Book.GenerationId == generationId,
                cancellationToken);
            ResetImportProgress(state, timeProvider.GetUtcNow());
            state.LastDuration = now - startedAt;
            state.Status = "Completed";
            state.ProgressMessage = null;
            state.FailureMessage = null;
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            LogIncrementalSyncCompleted(updates.Count, state.BookCount, state.FormatCount, state.LastDuration);
            return new GutenbergCatalogSyncResult(true, GutenbergCatalogRepository.ToStatus(state, null));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            database.ChangeTracker.Clear();
            await RecordInterruptionAsync();
            throw;
        }
        catch (Exception exception)
        {
            LogIncrementalSyncFailed(exception);
            database.ChangeTracker.Clear();
            var failedState = await GetOrCreateStateAsync(CancellationToken.None);
            failedState.Status = "Failed";
            failedState.FailureMessage = exception.Message[..Math.Min(exception.Message.Length, 2_000)];
            failedState.ProgressMessage = null;
            failedState.LastDuration = timeProvider.GetUtcNow() - startedAt;
            await database.SaveChangesAsync(CancellationToken.None);
            return new GutenbergCatalogSyncResult(false, GutenbergCatalogRepository.ToStatus(failedState, null), exception.Message);
        }
    }

    private async Task<GutenbergCatalogSyncResult> SynchronizeOnceAsync(CancellationToken cancellationToken)
    {
        var startedAt = timeProvider.GetUtcNow();
        var state = await GetOrCreateStateAsync(cancellationToken);
        await RemoveUnpublishedGenerationsAsync(state.ActiveGenerationId, cancellationToken);
        state.LastAttemptUtc = startedAt;
        state.Status = "Downloading";
        state.FailureMessage = null;
        state.DownloadedBytes = 0;
        state.LastArchiveSizeBytes = null;
        state.SourceHost = null;
        state.ProgressMessage = "Downloading the full catalogue because the daily feed cannot cover the gap since the last successful check.";
        ResetImportProgress(state, startedAt);
        await database.SaveChangesAsync(cancellationToken);

        var generationId = Guid.NewGuid();
        var bookCount = 0;
        var formatCount = 0;
        var parseErrorCount = 0;
        try
        {
            var archiveSource = await GetFromSourcesAsync(
                options.Value.ArchiveUrls.Select(url => new Uri(url, UriKind.Absolute)).ToArray(),
                HttpCompletionOption.ResponseHeadersRead,
                0,
                cancellationToken);
            using var response = archiveSource.Response;
            var sourceModified = response.Content.Headers.LastModified;
            if (state.ActiveGenerationId is not null &&
                sourceModified is { } offered &&
                ImportedArchiveDate(state) is { } imported &&
                offered <= imported)
            {
                // Disposing the unread response abandons the body. Importing it
                // would at best repeat the active catalogue and at worst roll it back.
                return await RecordSourceNotUpdatedAsync(state, archiveSource, offered, startedAt, cancellationToken);
            }

            state.LastArchiveSizeBytes = response.Content.Headers.ContentLength;
            state.LastProgressUtc = timeProvider.GetUtcNow();
            await database.SaveChangesAsync(cancellationToken);

            await using var archive = await response.Content.ReadAsStreamAsync(cancellationToken);
            var temporaryTarPath = Path.Combine(Path.GetTempPath(), $"family-librarian-gutenberg-{Guid.NewGuid():N}.tar");
            var temporaryArchivePath = temporaryTarPath + ".bz2";
            try
            {
                await using (var compressed = new FileStream(temporaryArchivePath, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    var received = await GutenbergCatalogDownload.CopyAsync(archive, compressed, timeProvider,
                        async (bytes, token) =>
                        {
                            state.DownloadedBytes = bytes;
                            state.LastProgressUtc = timeProvider.GetUtcNow();
                            await database.SaveChangesAsync(token);
                        }, cancellationToken);
                    if (state.LastArchiveSizeBytes is { } expected && received != expected)
                        throw new EndOfStreamException($"The catalogue download ended after {received:N0} of {expected:N0} bytes.");
                }

                state.Status = "Decompressing";
                state.ProgressMessage = "Download complete. Decompressing the catalogue before importing book records.";
                state.LastProgressUtc = timeProvider.GetUtcNow();
                await database.SaveChangesAsync(cancellationToken);
                await using var temporaryTar = new FileStream(
                    temporaryTarPath,
                    FileMode.CreateNew,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1024 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                using (var decompressor = StartDecompressor(temporaryArchivePath))
                {
                    try
                    {
                        var error = decompressor.StandardError.ReadToEndAsync(cancellationToken);
                        await GutenbergCatalogDownload.CopyAsync(decompressor.StandardOutput.BaseStream, temporaryTar, timeProvider,
                            async (_, token) =>
                            {
                                state.LastProgressUtc = timeProvider.GetUtcNow();
                                await database.SaveChangesAsync(token);
                            }, cancellationToken);
                        await decompressor.WaitForExitAsync(cancellationToken);
                        var decompressorError = await error;
                        if (decompressor.ExitCode != 0)
                            throw new InvalidDataException($"The bzip2 decoder failed: {decompressorError.Trim()}");
                    }
                    finally
                    {
                        if (!decompressor.HasExited)
                        {
                            decompressor.Kill(entireProcessTree: true);
                            await decompressor.WaitForExitAsync(CancellationToken.None);
                        }
                    }
                }

                state.Status = "Parsing";
                state.ProgressMessage = "Reading catalogue records and importing books in batches.";
                state.LastProgressUtc = timeProvider.GetUtcNow();
                await database.SaveChangesAsync(cancellationToken);
                temporaryTar.Position = 0;
                using var tar = new TarReader(temporaryTar, leaveOpen: true);
                TarEntry? entry;
                while ((entry = tar.GetNextEntry()) is not null)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                        entry.DataStream is null ||
                        !entry.Name.EndsWith(".rdf", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    try
                    {
                        var book = ParseBook(entry.DataStream, generationId);
                        if (book is null)
                        {
                            continue;
                        }

                        formatCount += book.Formats.Count;
                        database.GutenbergCatalogBooks.Add(book);
                        bookCount++;
                    }
                    catch (Exception exception) when (exception is XmlException or FormatException or InvalidDataException)
                    {
                        parseErrorCount++;
                    }

                    if (bookCount > 0 && bookCount % options.Value.BatchSize == 0)
                    {
                        state.Status = "Importing";
                        state.InProgressBookCount = bookCount;
                        state.InProgressFormatCount = formatCount;
                        state.ParseErrorCount = parseErrorCount;
                        state.LastProgressUtc = timeProvider.GetUtcNow();
                        await database.SaveChangesAsync(cancellationToken);
                        database.ChangeTracker.Clear();
                        state = await GetOrCreateStateAsync(cancellationToken);
                    }
                }
            }
            finally
            {
                File.Delete(temporaryTarPath);
                File.Delete(temporaryArchivePath);
            }

            await database.SaveChangesAsync(cancellationToken);
            state = await GetOrCreateStateAsync(cancellationToken);
            ValidateImportedGeneration(state, bookCount, formatCount, parseErrorCount);

            state.ActiveGenerationId = generationId;
            state.LastSuccessfulSyncUtc = timeProvider.GetUtcNow();
            // Saved only here so that a failed download is never mistaken for an
            // imported archive.
            state.LastSourceModifiedUtc = sourceModified;
            state.BookCount = bookCount;
            state.FormatCount = formatCount;
            ResetImportProgress(state, timeProvider.GetUtcNow());
            state.ParseErrorCount = parseErrorCount;
            state.LastDuration = timeProvider.GetUtcNow() - startedAt;
            state.Status = "Completed";
            state.FailureMessage = null;
            state.ProgressMessage = null;
            await database.SaveChangesAsync(cancellationToken);

            LogImportCompleted(bookCount, formatCount, parseErrorCount, state.LastDuration);
            return new GutenbergCatalogSyncResult(true, GutenbergCatalogRepository.ToStatus(state, null));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            database.ChangeTracker.Clear();
            await RemoveImportedGenerationAsync(generationId, CancellationToken.None);
            await RecordInterruptionAsync();
            throw;
        }
        catch (Exception exception)
        {
            LogImportFailed(exception);
            database.ChangeTracker.Clear();
            await RemoveImportedGenerationAsync(generationId, CancellationToken.None);
            var failedState = await GetOrCreateStateAsync(CancellationToken.None);
            failedState.Status = "Failed";
            failedState.FailureMessage = exception.Message[..Math.Min(exception.Message.Length, 2_000)];
            failedState.ProgressMessage = null;
            failedState.ParseErrorCount = parseErrorCount;
            failedState.LastDuration = timeProvider.GetUtcNow() - startedAt;
            await database.SaveChangesAsync(CancellationToken.None);
            if (IsRetryableImportFailure(exception))
            {
                throw new RetryableCatalogImportException(exception);
            }

            return new GutenbergCatalogSyncResult(false, GutenbergCatalogRepository.ToStatus(failedState, null), exception.Message);
        }
    }

    private async Task RemoveImportedGenerationAsync(Guid generationId, CancellationToken cancellationToken)
    {
        database.ChangeTracker.Clear();
        await database.GutenbergCatalogBooks
            .Where(book => book.GenerationId == generationId)
            .ExecuteDeleteAsync(cancellationToken);
    }

    private static void ResetImportProgress(GutenbergCatalogSyncStateEntity state, DateTimeOffset progressedAt)
    {
        state.InProgressBookCount = 0;
        state.InProgressFormatCount = 0;
        state.LastProgressUtc = progressedAt;
    }

    private bool RequiresFullReconciliation(GutenbergCatalogSyncStateEntity state)
    {
        if (state.ActiveGenerationId is null)
        {
            return true;
        }

        var coveredThrough = CoveredThrough(state);
        return coveredThrough is null || IsOlderThanDailyCoverage(coveredThrough.Value);
    }

    // A full import is only as current as its archive, which a lagging source may
    // have published long before the download. An incremental check, which
    // requires a current feed, covers up to when it ran.
    private static DateTimeOffset? CoveredThrough(GutenbergCatalogSyncStateEntity state)
    {
        var latestCheck = GutenbergCatalogRepository.LatestSuccessfulCheck(state);
        return latestCheck == state.LastSuccessfulSyncUtc
            ? ImportedArchiveDate(state) ?? latestCheck
            : latestCheck;
    }

    // Earlier releases saved the source date before the download finished. A date
    // later than the last successful import cannot belong to that import.
    private static DateTimeOffset? ImportedArchiveDate(GutenbergCatalogSyncStateEntity state) =>
        state.LastSourceModifiedUtc is { } modified &&
        state.LastSuccessfulSyncUtc is { } importedAt &&
        modified <= importedAt
            ? modified
            : null;

    private bool IsOlderThanDailyCoverage(DateTimeOffset value) =>
        timeProvider.GetUtcNow() - value > TimeSpan.FromHours(options.Value.MaximumIncrementalGapHours);

    // This is neither a success nor a failure. No checkpoint moves, so the next
    // check still knows the catalogue has a gap to close.
    private async Task<GutenbergCatalogSyncResult> RecordSourceNotUpdatedAsync(
        GutenbergCatalogSyncStateEntity state,
        GutenbergCatalogSourceResponse source,
        DateTimeOffset sourceModified,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken)
    {
        var primaryNote = source.SourceIndex == 0 ? string.Empty : " The primary source is unavailable.";
        state.Status = "SourceNotUpdated";
        state.ProgressMessage = string.Create(
            CultureInfo.InvariantCulture,
            $"{source.Source.Host} has no catalogue newer than the one already imported (source dated {sourceModified.UtcDateTime:yyyy-MM-dd} UTC).{primaryNote} Nothing was downloaded. Your local catalogue is searchable, and later checks will try again.");
        state.FailureMessage = null;
        ResetImportProgress(state, timeProvider.GetUtcNow());
        state.LastDuration = timeProvider.GetUtcNow() - startedAt;
        await database.SaveChangesAsync(cancellationToken);

        LogSourceNotUpdated(source.Source.Host, sourceModified);
        return new GutenbergCatalogSyncResult(true, GutenbergCatalogRepository.ToStatus(state, null));
    }

    /// <summary>Returns null when the feed is too old to show that the catalogue is current.</summary>
    private async Task<IReadOnlyList<int>?> DownloadRecentUpdatesAsync(CancellationToken cancellationToken)
    {
        var feedSource = await GetFromSourcesAsync(
            options.Value.RecentUpdatesFeedUrls.Select(url => new Uri(url, UriKind.Absolute)).ToArray(),
            HttpCompletionOption.ResponseContentRead,
            0,
            cancellationToken);
        using var response = feedSource.Response;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        });
        var document = XDocument.Load(reader, LoadOptions.None);
        // A feed that states no date at all cannot be judged and is accepted.
        if ((ReadFeedDate(document) ?? response.Content.Headers.LastModified) is { } published &&
            IsOlderThanDailyCoverage(published))
        {
            LogStaleFeed(feedSource.Source.Host, published);
            return null;
        }

        return document.Descendants("item")
            .Select(item => item.Element("link")?.Value.Trim())
            .Select(TryGetGutenbergIdFromLink)
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
    }

    private static DateTimeOffset? ReadFeedDate(XDocument document)
    {
        var channel = document.Root?.Element("channel");
        var value = channel?.Element("lastBuildDate")?.Value ?? channel?.Element("pubDate")?.Value;
        return DateTimeOffset.TryParse(
            value?.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    private async Task<GutenbergCatalogSourceResponse> GetFromSourcesAsync(
        IReadOnlyList<Uri> sources,
        HttpCompletionOption completionOption,
        int startIndex,
        CancellationToken cancellationToken)
    {
        var result = await GutenbergCatalogSourceFetcher.GetAsync(
            httpClient,
            sources,
            options.Value.SourceResponseTimeout,
            completionOption,
            startIndex,
            cancellationToken,
            async (source, token) =>
            {
                var state = await GetOrCreateStateAsync(token);
                state.SourceHost = source.Host;
                state.LastProgressUtc = timeProvider.GetUtcNow();
                await database.SaveChangesAsync(token);
            });
        // Only the switch is logged; later requests that start at the working
        // source would otherwise warn once per updated book.
        if (result.SourceIndex != startIndex)
        {
            LogFallbackSourceUsed(result.Source.Host, result.Source.AbsolutePath);
        }

        return result;
    }

    private Uri[] CreateRdfUris(int gutenbergId) => options.Value.EbookRdfBaseUrls
        .Select(baseUrl => new Uri(new Uri(baseUrl, UriKind.Absolute), $"{gutenbergId}/pg{gutenbergId}.rdf"))
        .ToArray();

    private static int? TryGetGutenbergIdFromLink(string? link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var segments = uri.Segments.Select(segment => segment.Trim('/')).Where(segment => segment.Length > 0).ToArray();
        return segments.Length >= 2 &&
            string.Equals(segments[^2], "ebooks", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(segments[^1], CultureInfo.InvariantCulture, out var gutenbergId)
            ? gutenbergId
            : null;
    }

    private static void ApplyUpdate(GutenbergCatalogBookEntity target, GutenbergCatalogBookEntity source)
    {
        target.SourceFingerprint = source.SourceFingerprint;
        target.Title = source.Title;
        target.NormalizedTitle = source.NormalizedTitle;
        target.MediaType = source.MediaType;
        target.IssuedDate = source.IssuedDate;
        target.RightsStatus = source.RightsStatus;
        target.RightsText = source.RightsText;
        target.DownloadCount = source.DownloadCount;
        target.Summary = source.Summary;
        target.People.Clear();
        target.Languages.Clear();
        target.Formats.Clear();
        target.People.AddRange(source.People);
        target.Languages.AddRange(source.Languages);
        target.Formats.AddRange(source.Formats);
    }

    private async Task RemoveUnpublishedGenerationsAsync(Guid? activeGenerationId, CancellationToken cancellationToken)
    {
        var unpublished = activeGenerationId is { } activeGenerationIdValue
            ? database.GutenbergCatalogBooks.Where(book => book.GenerationId != activeGenerationIdValue)
            : database.GutenbergCatalogBooks;
        await unpublished.ExecuteDeleteAsync(cancellationToken);
    }

    private static Process StartDecompressor(string archivePath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "bzip2",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("--decompress");
        startInfo.ArgumentList.Add("--stdout");
        startInfo.ArgumentList.Add(archivePath);
        return Process.Start(startInfo) ?? throw new InvalidOperationException("Unable to start the bzip2 decoder.");
    }

    private async Task RecordInterruptionAsync()
    {
        var state = await GetOrCreateStateAsync(CancellationToken.None);
        state.Status = "Failed";
        state.FailureMessage = "The catalogue refresh was interrupted when the application stopped. Refresh again to retry.";
        state.ProgressMessage = null;
        await database.SaveChangesAsync(CancellationToken.None);
    }

    private static bool IsRetryableImportFailure(Exception exception) =>
        exception is HttpRequestException or IOException;

    private sealed class RetryableCatalogImportException(Exception innerException)
        : Exception(innerException.Message, innerException);

    private async Task<GutenbergCatalogSyncStateEntity> GetOrCreateStateAsync(CancellationToken cancellationToken)
    {
        var state = await database.GutenbergCatalogSyncStates
            .SingleOrDefaultAsync(item => item.Id == GutenbergCatalogSyncStateEntity.SingletonId, cancellationToken);
        if (state is not null)
        {
            return state;
        }

        state = new GutenbergCatalogSyncStateEntity();
        database.GutenbergCatalogSyncStates.Add(state);
        return state;
    }

    private void ValidateImportedGeneration(
        GutenbergCatalogSyncStateEntity previous,
        int bookCount,
        int formatCount,
        int parseErrorCount)
    {
        if (bookCount < options.Value.MinimumBookCount)
        {
            throw new InvalidDataException($"The RDF catalogue contained only {bookCount} books.");
        }

        if (previous.BookCount > 0 && bookCount * 100L < previous.BookCount * options.Value.MinimumPreviousCatalogPercent)
        {
            throw new InvalidDataException("The imported RDF catalogue is unexpectedly smaller than the active catalogue.");
        }

        if (formatCount == 0)
        {
            throw new InvalidDataException("The RDF catalogue contained no file formats.");
        }

        if (parseErrorCount * 100L > Math.Max(bookCount, 1L) * 5L)
        {
            throw new InvalidDataException("Too many RDF records could not be parsed.");
        }
    }

    private static GutenbergCatalogBookEntity? ParseBook(Stream stream, Guid generationId)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        });
        var document = XDocument.Load(reader, LoadOptions.None);
        var ebook = document.Descendants(PgTerms + "ebook").SingleOrDefault();
        if (ebook is null || !TryGetGutenbergId(ebook, out var gutenbergId))
        {
            return null;
        }

        var title = Value(ebook, DcTerms + "title");
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var rights = Value(ebook, DcTerms + "rights");
        var book = new GutenbergCatalogBookEntity
        {
            GenerationId = generationId,
            GutenbergId = gutenbergId,
            SourceFingerprint = ComputeFingerprint(document),
            Title = title,
            NormalizedTitle = GutenbergCatalogRepository.Normalize(title),
            MediaType = Value(ebook, DcTerms + "type", Rdf + "value") ?? "Unknown",
            IssuedDate = ParseDate(Value(ebook, DcTerms + "issued")),
            RightsText = rights,
            RightsStatus = ClassifyRights(rights),
            DownloadCount = ParseInt(Value(ebook, PgTerms + "downloads")),
            Summary = Value(ebook, PgTerms + "marc520")
        };

        AddPeople(book, ebook, DcTerms + "creator", GutenbergPersonRole.Author);
        AddPeople(book, ebook, DcTerms + "contributor", GutenbergPersonRole.Editor);
        AddPeople(book, ebook, DcTerms + "translator", GutenbergPersonRole.Translator);
        foreach (var language in ebook.Elements(DcTerms + "language")
                     .Select(element => Value(element, Rdf + "Description", Rdf + "value") ??
                                        element.Descendants(Rdf + "value").FirstOrDefault()?.Value)
                     .Where(value => !string.IsNullOrWhiteSpace(value))
                     .Select(value => value!.Trim().ToLowerInvariant())
                     .Distinct(StringComparer.Ordinal))
        {
            book.Languages.Add(new GutenbergCatalogLanguageEntity { LanguageCode = language });
        }

        foreach (var file in document.Descendants(PgTerms + "file"))
        {
            var source = file.Attribute(Rdf + "about")?.Value;
            if (!TryGetSourcePath(source, out var sourcePath))
            {
                continue;
            }

            var mime = file.Descendants(DcTerms + "format").Descendants(Rdf + "value")
                .Select(value => value.Value.Trim()).FirstOrDefault() ?? "application/octet-stream";
            book.Formats.Add(new GutenbergCatalogFormatEntity
            {
                SourcePath = sourcePath,
                MimeType = mime,
                FormatKind = ClassifyFormat(sourcePath, mime).ToString(),
                FileSizeBytes = ParseLong(Value(file, DcTerms + "extent")),
                ModifiedAtUtc = ParseDateTime(Value(file, DcTerms + "modified"))
            });
        }

        return book;
    }

    private static string ComputeFingerprint(XDocument document) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(document.ToString(SaveOptions.DisableFormatting))));

    private static void AddPeople(GutenbergCatalogBookEntity book, XElement ebook, XName relation, GutenbergPersonRole role)
    {
        foreach (var relationElement in ebook.Elements(relation))
        {
            var agent = relationElement.Descendants(PgTerms + "agent").FirstOrDefault();
            var name = agent is null ? null : Value(agent, PgTerms + "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            book.People.Add(new GutenbergCatalogPersonEntity
            {
                Name = name,
                NormalizedName = GutenbergCatalogRepository.Normalize(name),
                BirthYear = ParseInt(Value(agent!, PgTerms + "birthdate")),
                DeathYear = ParseInt(Value(agent!, PgTerms + "deathdate")),
                Role = role.ToString(),
                SortOrder = book.People.Count
            });
        }
    }

    private static bool TryGetGutenbergId(XElement ebook, out int gutenbergId)
    {
        gutenbergId = 0;
        var about = ebook.Attribute(Rdf + "about")?.Value;
        return about is not null && int.TryParse(about.Split('/').Last(), CultureInfo.InvariantCulture, out gutenbergId);
    }

    private static string? Value(XElement element, XName child) => element.Element(child)?.Value.Trim();

    private static string? Value(XElement element, XName child, XName descendant) =>
        element.Element(child)?.Descendants(descendant).FirstOrDefault()?.Value.Trim();

    private static DateOnly? ParseDate(string? value) => DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static DateTimeOffset? ParseDateTime(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;

    private static int? ParseInt(string? value) => int.TryParse(value, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static long? ParseLong(string? value) => long.TryParse(value, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static string ClassifyRights(string? rights) =>
        rights?.Contains("public domain", StringComparison.OrdinalIgnoreCase) == true ? "PublicDomainUS" :
        rights?.Contains("copyright", StringComparison.OrdinalIgnoreCase) == true ? "Copyrighted" : "Unknown";

    private static GutenbergFormatKind ClassifyFormat(string path, string mimeType) =>
        path.EndsWith(".epub3.images", StringComparison.OrdinalIgnoreCase) || path.EndsWith("-images-3.epub", StringComparison.OrdinalIgnoreCase) ? GutenbergFormatKind.Epub3Images :
        path.EndsWith(".epub.images", StringComparison.OrdinalIgnoreCase) || path.EndsWith("-images.epub", StringComparison.OrdinalIgnoreCase) ? GutenbergFormatKind.EpubImages :
        mimeType.Equals("application/epub+zip", StringComparison.OrdinalIgnoreCase) ? GutenbergFormatKind.EpubNoImages :
        ClassifyAudioFormat(path, mimeType);

    // Project Gutenberg's audio mirrors serve each codec from its own
    // subdirectory/extension (.../mp3/x.mp3, .../m4b/x.m4b, .../ogg/x.ogg),
    // which is the only reliable signal here: Ogg Vorbis and legacy Speex
    // (.spx) both report the identical dcterms:format mime "audio/ogg", so
    // mime type alone cannot tell a real Ogg Vorbis track from a Speex one.
    private static GutenbergFormatKind ClassifyAudioFormat(string path, string mimeType)
    {
        var dot = path.LastIndexOf('.');
        var extension = dot < 0 ? string.Empty : path[(dot + 1)..].ToLowerInvariant();
        return (mimeType.ToLowerInvariant(), extension) switch
        {
            ("audio/mpeg", "mp3") => GutenbergFormatKind.AudioMp3,
            ("audio/mp4", "m4b") => GutenbergFormatKind.AudioM4b,
            ("audio/ogg", "ogg" or "oga") => GutenbergFormatKind.AudioOgg,
            _ => GutenbergFormatKind.Other
        };
    }

    private static bool TryGetSourcePath(string? source, out string path)
    {
        path = string.Empty;
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        path = uri.AbsolutePath;
        return path.Length > 1;
    }

    [LoggerMessage(EventId = 901, Level = LogLevel.Information, Message = "gutenberg.catalog.import.completed: {BookCount} books, {FormatCount} formats, {ParseErrorCount} parse errors in {Duration}.")]
    private partial void LogImportCompleted(int bookCount, int formatCount, int parseErrorCount, TimeSpan? duration);

    [LoggerMessage(EventId = 902, Level = LogLevel.Warning, Message = "gutenberg.catalog.import.failed")]
    private partial void LogImportFailed(Exception exception);

    [LoggerMessage(EventId = 905, Level = LogLevel.Information, Message = "gutenberg.catalog.incremental.completed: {UpdatedFeedEntries} feed entries checked; {BookCount} books and {FormatCount} formats are locally searchable in {Duration}.")]
    private partial void LogIncrementalSyncCompleted(int updatedFeedEntries, int bookCount, int formatCount, TimeSpan? duration);

    [LoggerMessage(EventId = 906, Level = LogLevel.Warning, Message = "gutenberg.catalog.incremental.failed")]
    private partial void LogIncrementalSyncFailed(Exception exception);

    [LoggerMessage(EventId = 907, Level = LogLevel.Warning, Message = "gutenberg.catalog.source.fallback: the primary source was unavailable; served by {SourceHost} ({SourcePath}).")]
    private partial void LogFallbackSourceUsed(string sourceHost, string sourcePath);

    [LoggerMessage(EventId = 908, Level = LogLevel.Warning, Message = "gutenberg.catalog.source.not-updated: {SourceHost} offers no archive newer than the imported one (dated {SourceModified}).")]
    private partial void LogSourceNotUpdated(string sourceHost, DateTimeOffset sourceModified);

    [LoggerMessage(EventId = 909, Level = LogLevel.Warning, Message = "gutenberg.catalog.feed.stale: {SourceHost} served a daily feed dated {PublishedAt}.")]
    private partial void LogStaleFeed(string sourceHost, DateTimeOffset publishedAt);

    [LoggerMessage(EventId = 904, Level = LogLevel.Warning, Message = "gutenberg.catalog.import.retrying: attempt {Attempt} of {MaximumAttempts}.")]
    private partial void LogImportRetrying(int attempt, int maximumAttempts, Exception exception);
}

using System.Buffers.Binary;
using FamilyLibrarian.Application.Communications;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Communications;

namespace FamilyLibrarian.Infrastructure.Tests.Communications;

/// <summary>PHOTO-ID-1: a photo's address is checked before it becomes a URL, and the better readable copy is chosen.</summary>
[TestClass]
public sealed class MatrixPhotosTests
{
    [TestMethod]
    [DataRow("mxc://example.org/abc123", "example.org", "abc123")]
    [DataRow("mxc://matrix.example.org:8448/A_b-9", "matrix.example.org:8448", "A_b-9")]
    [DataRow("mxc://[2001:db8::1]:8448/x", "[2001:db8::1]:8448", "x")]
    public void AWellFormedAddressIsAccepted(string value, string server, string media)
    {
        var uri = MatrixMediaUri.TryParse(value);

        Assert.AreEqual((server, media), (uri!.ServerName, uri.MediaId));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("https://example.org/abc")]
    [DataRow("mxc://example.org/")]
    [DataRow("mxc:///abc")]
    [DataRow("mxc://../abc")]
    [DataRow("mxc://example.org/../../admin")]
    [DataRow("mxc://example.org/a%2Fb")]
    [DataRow("mxc://example.org/a?b=c")]
    [DataRow("mxc://user@example.org/abc")]
    [DataRow("mxc://example.org/abc\n")]
    public void AnythingElseIsRefused(string? value) => Assert.IsNull(MatrixMediaUri.TryParse(value));

    private static byte[] Png(int width, int height)
    {
        var bytes = new byte[300];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 13);
        "IHDR"u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), (uint)height);
        return bytes;
    }

    private static async Task<(byte[]? Photo, int Downloads)> FetchAsync(byte[]? scaled, byte[]? original)
    {
        var client = new MediaClient(scaled, original);
        var photo = await MatrixPhotoFetcher.FetchAsync(
            client, new MatrixSettings(DateTimeOffset.UnixEpoch), "token",
            new MatrixInboundImage(MatrixMediaUri.TryParse("mxc://example.org/a")), CancellationToken.None);
        return (photo, client.Downloads);
    }

    [TestMethod]
    public async Task TheScaledCopyIsUsedUnlessItIsMissingOrTooSmallToRead()
    {
        byte[] large = Png(1200, 1600), small = Png(450, 600), original = Png(1536, 2048), tooBig = Png(3024, 4032);

        Assert.AreEqual((large, 1), await FetchAsync(large, original));
        Assert.AreEqual((original, 2), await FetchAsync(small, original));
        Assert.AreEqual((original, 2), await FetchAsync(null, original));
        Assert.AreEqual((small, 2), await FetchAsync(small, tooBig), "A small readable copy beats an original over the limits.");
        Assert.AreEqual((small, 2), await FetchAsync(small, null));
        Assert.AreEqual((tooBig, 2), await FetchAsync(null, tooBig), "Refused later, with the real reason.");
        Assert.AreEqual(((byte[]?)null, 2), await FetchAsync(null, null));
    }

    [TestMethod]
    public async Task AMalformedAddressIsNeverFetched()
    {
        var client = new MediaClient(Png(1200, 1600), null);

        Assert.IsNull(await MatrixPhotoFetcher.FetchAsync(
            client, new MatrixSettings(DateTimeOffset.UnixEpoch), "token", new MatrixInboundImage(null), CancellationToken.None));
        Assert.AreEqual(0, client.Downloads);
    }

    private sealed class MediaClient(byte[]? scaledCopy, byte[]? original) : IMatrixClient
    {
        public int Downloads { get; private set; }

        public Task<byte[]?> DownloadImageAsync(
            MatrixSettings settings, string accessToken, MatrixMediaUri uri, bool scaled, CancellationToken cancellationToken)
        {
            Downloads++;
            return Task.FromResult(scaled ? scaledCopy : original);
        }

        public Task<ConnectionTestOutcome> TestConnectionAsync(MatrixSettings settings, string accessToken, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<MatrixRoomResult> GetOrCreateDirectRoomAsync(MatrixSettings settings, string accessToken, string matrixUserId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SendResult> SendMessageAsync(MatrixSettings settings, string accessToken, string roomId, string text, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<MatrixSendResult> SendRichMessageAsync(MatrixSettings settings, string accessToken, string roomId, string plainBody, string htmlBody, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SendResult> EditMessageAsync(MatrixSettings settings, string accessToken, string roomId, string eventId, string plainBody, string htmlBody, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<MatrixSyncResult> SyncAsync(MatrixSettings settings, string accessToken, string? since, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}

using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;
using soft.square.net.WebApi.Modules.Social.UseCases.Videos;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// Reads the video file from the address the draft names (a file the platform serves), from a byte offset on (an HTTP range; a server
/// that ignores ranges is read and skipped). Only the hosts the settings allow; redirects are not followed (a redirect could leave
/// the allowed hosts). Anonymous: the file must be readable without a sign-in.
/// </summary>
public sealed class HttpVideoSource(IHttpClientFactory clients, IOptions<SocialOptions> options) : IVideoSource
{
    public async Task<NetworkOutcome<VideoFile>> OpenAsync(string sourceRef, long offset, CancellationToken ct)
    {
        var o = options.Value;
        if (!VideoViews.SourceAllowed(sourceRef, o))
            return NetworkOutcome<VideoFile>.Fail(NetworkErrorKind.Rejected, "The video file is not at an address the settings allow.");

        HttpResponseMessage response;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, sourceRef);
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
            response = await clients.CreateClient(YouTubeNetwork.SourceClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException && !ct.IsCancellationRequested)
        {
            return NetworkOutcome<VideoFile>.Fail(NetworkErrorKind.Unavailable, "The video file could not be read. Try again later.");
        }

        var status = (int)response.StatusCode;
        if (status is >= 300 and < 400) { response.Dispose(); return NetworkOutcome<VideoFile>.Fail(NetworkErrorKind.Rejected, "The video file's address redirects, which is not followed."); }
        if (status == 404 || status == 410 || status == 403 || status == 401) { response.Dispose(); return NetworkOutcome<VideoFile>.Fail(NetworkErrorKind.Rejected, "The video file was not found (or needs a sign-in)."); }
        if (!response.IsSuccessStatusCode) { response.Dispose(); return NetworkOutcome<VideoFile>.Fail(NetworkErrorKind.Unavailable, "The video file's server had a problem. Try again later."); }

        long total;
        var skip = 0L;
        if (status == 206 && response.Content.Headers.ContentRange?.Length is { } rangeTotal) total = rangeTotal;
        else
        {
            total = response.Content.Headers.ContentLength ?? -1;
            skip = offset; // the server sent the whole file: skip what was uploaded already
        }
        if (total <= 0) { response.Dispose(); return NetworkOutcome<VideoFile>.Fail(NetworkErrorKind.Rejected, "The video file's size is unknown or zero."); }
        if (total > (long)Math.Max(1, o.YouTube.MaxVideoMegabytes) * 1024 * 1024)
        {
            response.Dispose();
            return NetworkOutcome<VideoFile>.Fail(NetworkErrorKind.Rejected, $"The video file is larger than the {o.YouTube.MaxVideoMegabytes} MB the settings allow.");
        }

        var stream = await response.Content.ReadAsStreamAsync(ct);
        if (skip > 0) await Discard(stream, skip, ct);
        var type = response.Content.Headers.ContentType?.MediaType is { } t && t.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ? t : "application/octet-stream";
        return NetworkOutcome<VideoFile>.Success(new VideoFile(new OwnedStream(stream, response), total, type));
    }

    private static async Task Discard(Stream stream, long count, CancellationToken ct)
    {
        var buffer = new byte[81920];
        while (count > 0)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, count)), ct);
            if (read == 0) break;
            count -= read;
        }
    }

    /// <summary>A stream that disposes the response with it.</summary>
    private sealed class OwnedStream(Stream inner, IDisposable owner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { inner.Dispose(); owner.Dispose(); } base.Dispose(disposing); }
    }
}

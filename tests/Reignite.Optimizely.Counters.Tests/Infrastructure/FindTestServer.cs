using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Reignite.Optimizely.Counters.Tests.Infrastructure
{
    /// <summary>
    /// A minimal HTTP server standing in for the Find service, so a real <c>EPiServer.Find.Client</c>
    /// can be driven end to end without a Find index or a licence.
    /// <para>
    /// Raw sockets rather than <see cref="HttpListener"/>, which on Windows needs a URL reservation
    /// unless the process is elevated - and a test that passes on an administrator's machine and
    /// fails in CI is worse than no test. Answers every request with the configured status and body,
    /// and records the path of each one, which is what lets a test prove a call really went over
    /// the wire rather than being short-circuited by a cache.
    /// </para>
    /// </summary>
    public sealed class FindTestServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly ConcurrentQueue<string> _requests = new ConcurrentQueue<string>();

        public FindTestServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Task.Run(AcceptLoop);
        }

        /// <summary>Base address, with a trailing slash, as Find expects its service URL.</summary>
        public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";

        /// <summary>Status returned for every request. 200 unless a test is simulating an outage.</summary>
        public int Status { get; set; } = 200;

        /// <summary>One line per request received: method, then path and query.</summary>
        public string[] Requests => _requests.ToArray();

        /// <summary>Count of requests whose line contains <paramref name="fragment"/>.</summary>
        public int CountRequests(string fragment)
        {
            var count = 0;

            foreach (var request in _requests)
            {
                if (request.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    count++;
                }
            }

            return count;
        }

        private async Task AcceptLoop()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;

                try
                {
                    client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (Exception) when (_stop.IsCancellationRequested)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                _ = Task.Run(() => Serve(client));
            }
        }

        private async Task Serve(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();

                // Keep-alive: Find reuses connections, so a request can follow a request.
                while (!_stop.IsCancellationRequested)
                {
                    var head = await ReadHead(stream).ConfigureAwait(false);

                    if (head == null)
                    {
                        return;
                    }

                    var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    var requestLine = lines[0].Split(' ');
                    _requests.Enqueue(requestLine[0] + " " + requestLine[1]);

                    await DrainBody(stream, lines).ConfigureAwait(false);

                    var body = Encoding.UTF8.GetBytes(BodyFor(requestLine[1]));
                    var response = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {Status} {(Status == 200 ? "OK" : "Error")}\r\n" +
                        "Content-Type: application/json\r\n" +
                        $"Content-Length: {body.Length}\r\n\r\n");

                    await stream.WriteAsync(response, 0, response.Length).ConfigureAwait(false);
                    await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Shaped like what Find's own response parsers read. A search needs a hits envelope; every
        /// other call is content with an acknowledgement.
        /// </summary>
        private static string BodyFor(string path) =>
            path.IndexOf("_search", StringComparison.OrdinalIgnoreCase) >= 0
                ? "{\"took\":2,\"timed_out\":false,\"hits\":{\"total\":0,\"max_score\":0.0,\"hits\":[]}}"
                : "{\"ok\":true,\"_index\":\"test\",\"_type\":\"doc\",\"_id\":\"1\",\"_version\":1,\"found\":true}";

        private static async Task<string?> ReadHead(Stream stream)
        {
            var buffer = new MemoryStream();
            var one = new byte[1];

            while (true)
            {
                var read = await stream.ReadAsync(one, 0, 1).ConfigureAwait(false);

                if (read == 0)
                {
                    return null;
                }

                buffer.WriteByte(one[0]);

                if (buffer.Length >= 4)
                {
                    var bytes = buffer.GetBuffer();
                    var n = (int)buffer.Length;

                    if (bytes[n - 4] == '\r' && bytes[n - 3] == '\n' && bytes[n - 2] == '\r' && bytes[n - 1] == '\n')
                    {
                        return Encoding.ASCII.GetString(bytes, 0, n - 4);
                    }
                }
            }
        }

        private static async Task DrainBody(Stream stream, string[] headerLines)
        {
            var length = 0;

            foreach (var line in headerLines)
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    length = int.Parse(line.Substring("Content-Length:".Length).Trim());
                }
            }

            var buffer = new byte[4096];

            while (length > 0)
            {
                var read = await stream.ReadAsync(buffer, 0, Math.Min(buffer.Length, length)).ConfigureAwait(false);

                if (read == 0)
                {
                    return;
                }

                length -= read;
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }
}

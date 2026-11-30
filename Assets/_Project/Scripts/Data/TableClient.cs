using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Safehouse.Data
{
    /// <summary>
    /// The game's connection to a live table on the Safehouse server (see TableProtocol). Messages arrive through
    /// <see cref="Received"/> on the thread that called <see cref="Connect"/> - Unity's main thread in the game -
    /// and <see cref="Closed"/> says why the connection ended.
    /// </summary>
    public sealed class TableClient : IDisposable
    {
        private readonly ClientWebSocket _socket = new ClientWebSocket();
        private readonly SemaphoreSlim _sending = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();

        public event Action<JObject> Received;
        public event Action<string> Closed;

        public bool Open => _socket.State == WebSocketState.Open;

        private TableClient()
        {
        }

        /// <summary>Connects with a sign-in token from the cloud save. Throws <see cref="CloudException"/> if it cannot.</summary>
        public static async Task<TableClient> Connect(string server, string token)
        {
            var http = new Uri(CloudClient.Normalize(server));
            var address = new UriBuilder(http) { Scheme = http.Scheme == "https" ? "wss" : "ws", Path = "api/table" }.Uri;
            var client = new TableClient();
            client._socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
            client._socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
            try
            {
                await client._socket.ConnectAsync(address, client._stop.Token);
            }
            catch (Exception error) when (error is WebSocketException || error is OperationCanceledException || error is IOException)
            {
                client.Dispose();
                throw new CloudException($"Cannot reach the table at {address}: {error.Message}. Is the server running, and are you signed in?");
            }

            _ = client.Listen();
            return client;
        }

        public async Task Send(JObject message)
        {
            var bytes = Encoding.UTF8.GetBytes(message.ToString(Formatting.None));
            await _sending.WaitAsync();
            try
            {
                if (!Open)
                {
                    throw new CloudException("Not connected to the table.");
                }

                await _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _stop.Token);
            }
            catch (Exception error) when (error is WebSocketException || error is OperationCanceledException)
            {
                throw new CloudException("The connection to the table dropped: " + error.Message);
            }
            finally
            {
                _sending.Release();
            }
        }

        private async Task Listen()
        {
            var reason = "The table closed.";
            var buffer = new byte[16 * 1024];
            try
            {
                while (Open)
                {
                    using (var message = new MemoryStream())
                    {
                        WebSocketReceiveResult part;
                        do
                        {
                            part = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), _stop.Token);
                            if (part.MessageType == WebSocketMessageType.Close)
                            {
                                Closed?.Invoke(reason);
                                return;
                            }

                            message.Write(buffer, 0, part.Count);
                            if (message.Length > TableProtocol.MaxMessageBytes)
                            {
                                throw new WebSocketException("A message from the server was too large.");
                            }
                        }
                        while (!part.EndOfMessage);

                        JObject parsed;
                        try
                        {
                            parsed = JObject.Parse(Encoding.UTF8.GetString(message.ToArray()));
                        }
                        catch (JsonException)
                        {
                            continue;
                        }

                        Received?.Invoke(parsed);
                    }
                }
            }
            catch (Exception error) when (error is WebSocketException || error is OperationCanceledException || error is IOException)
            {
                reason = _stop.IsCancellationRequested ? "Left the table." : "The connection to the table dropped: " + error.Message;
            }

            Closed?.Invoke(reason);
        }

        public void Dispose()
        {
            _stop.Cancel();
            _socket.Dispose();
        }
    }
}

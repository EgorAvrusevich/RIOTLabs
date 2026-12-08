using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using OnlineStore.Server.Handlers;
using OnlineStore.Server.Replication;
using OnlineStore.Shared.Protocol;

namespace OnlineStore.Server;

class Program
{
    private static readonly int Port = int.Parse(
        Environment.GetEnvironmentVariable("ONLINESTORE_PORT") ?? "5000");
    private static readonly string AppMode = Environment.GetEnvironmentVariable("APP_MODE") ?? "default";
    private static int _clientCounter = 0;
    private static OperationHandler Handler = null!;

    static async Task Main(string[] args)
    {
        Console.WriteLine("=== OnlineStore Server (ЛР №9, Kubernetes) ===");
        Console.WriteLine($"Режим приложения (APP_MODE): {AppMode}");

        // Инициализация Primary и Replica с одинаковым начальным состоянием.
        try
        {
            var replication = new ReplicationService(
                Data.AppDbContext.DbPath, Data.ReplicaDbContext.DbPath);
            Data.DbInitializer.ResetDatabase();
            replication.EnsureInitialized();
            Handler = new OperationHandler(replication);

            Console.WriteLine("Экземпляры данных:");
            Console.WriteLine($"  Primary → {replication.Primary.Status}");
            Console.WriteLine($"  Replica → {replication.Replica.Status}");
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Ошибка инициализации БД: {ex.Message}");
            Console.ResetColor();
            return;
        }

        var listener = new TcpListener(IPAddress.Any, Port);
        try
        {
            listener.Start();
        }
        catch (SocketException ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Не удалось запустить сервер на порту {Port}: {ex.Message}");
            Console.ResetColor();
            return;
        }

        Console.WriteLine($"Сервер запущен на порту {Port}. Ожидание подключений...");

        while (true)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => HandleClientAsync(client));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Ошибка приёма подключения: {ex.Message}");
            }
        }
    }

    static async Task HandleClientAsync(TcpClient client)
    {
        int clientId = Interlocked.Increment(ref _clientCounter);
        string clientTag = $"Client {clientId}";
        var endpoint = client.Client.RemoteEndPoint?.ToString() ?? "unknown";

        try
        {
            using var stream = client.GetStream();
            var buffer = new byte[65536];
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {clientTag} → CONNECTED ({endpoint})");

            while (client.Connected)
            {
                int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length);
                if (bytesRead == 0)
                    break;

                var json = Encoding.UTF8.GetString(buffer, 0, bytesRead).Trim();
                if (string.IsNullOrWhiteSpace(json))
                    continue;

                Request? request;
                try
                {
                    request = JsonSerializer.Deserialize<Request>(json, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });
                }
                catch (JsonException ex)
                {
                    await SendResponse(stream, new Response
                    {
                        Success = false,
                        Message = $"Некорректный JSON: {ex.Message}"
                    });
                    continue;
                }

                if (request == null || string.IsNullOrWhiteSpace(request.Operation))
                {
                    await SendResponse(stream, new Response
                    {
                        Success = false,
                        Message = "Отсутствует операция"
                    });
                    continue;
                }

                Console.WriteLine(
                    $"[{DateTime.Now:HH:mm:ss.fff}] {clientTag} → START ({request.Operation}, Thread: {Environment.CurrentManagedThreadId})");

                Response response;
                try
                {
                    response = Handler.Handle(request, clientTag);
                }
                catch (Exception ex)
                {
                    // Обработчик ловит ожидаемые ошибки сам; здесь — страховка,
                    // чтобы сервер не завершился из-за одного запроса.
                    response = new Response
                    {
                        Success = false,
                        Message = $"Внутренняя ошибка сервера: {ex.Message}"
                    };
                }

                Console.WriteLine(
                    $"[{DateTime.Now:HH:mm:ss.fff}] {clientTag} → END ({request.Operation}, Success={response.Success})");

                await SendResponse(stream, response);
            }
        }
        catch (IOException ex)
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Ошибка сети с {clientTag} ({endpoint}): {ex.Message}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Ошибка обработки {clientTag}: {ex.Message}");
        }
        finally
        {
            client.Close();
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {clientTag} → DISCONNECTED");
        }
    }

    static async Task SendResponse(NetworkStream stream, Response response)
    {
        var json = JsonSerializer.Serialize(response, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        var bytes = Encoding.UTF8.GetBytes(json);
        await stream.WriteAsync(bytes, 0, bytes.Length);
    }
}

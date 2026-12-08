using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using OnlineStore.Shared.Models;
using OnlineStore.Shared.Protocol;

namespace OnlineStore.Client;

public class ClientApp
{
    private readonly string _host;
    private readonly int _port;
    private readonly int _clientNumber;

    public ClientApp(int clientNumber = 1)
    {
        // Адрес сервера берётся из переменных окружения, чтобы клиент
        // можно было запускать и на хосте, и в контейнере без изменения кода.
        _host = Environment.GetEnvironmentVariable("ONLINESTORE_HOST") ?? "127.0.0.1";
        _port = int.Parse(Environment.GetEnvironmentVariable("ONLINESTORE_PORT") ?? "5000");
        _clientNumber = clientNumber;
    }

    public async Task RunAsync()
    {
        Console.WriteLine($"=== Клиент интернет-магазина #{_clientNumber} ===");
        Console.WriteLine($"Подключение к {_host}:{_port}...");

        // Подключение с повторными попытками: сервер может ещё не быть готов
        // при запуске через Docker Compose (зависимость запускается, но порт ещё не открыт).
        TcpClient client;
        try
        {
            client = await ConnectWithRetryAsync(TimeSpan.FromSeconds(30));
        }
        catch (SocketException ex)
        {
            Console.WriteLine($"Ошибка: сервер недоступен ({ex.Message})");
            return;
        }

        try
        {
            Console.WriteLine("Подключение установлено.\n");

            using var stream = client.GetStream();

            while (true)
            {
                PrintMenu();
                var choice = Console.ReadLine()?.Trim();

                switch (choice)
                {
                    case "0":
                        Console.WriteLine("Отключение...");
                        return;

                    case "1":
                        await SendAndPrint(stream, new Request
                        {
                            Operation = "GetProducts"
                        });
                        break;

                    case "2":
                        await SendAndPrint(stream, BuildProductRequest());
                        break;

                    case "3":
                        await SendAndPrint(stream, BuildCreateOrderRequest(useTransaction: true, simulateError: false));
                        break;

                    case "4":
                        await SendAndPrint(stream, BuildCreateOrderRequest(useTransaction: false, simulateError: false));
                        break;

                    case "5":
                        await SendAndPrint(stream, BuildCreateOrderRequest(useTransaction: true, simulateError: true));
                        break;

                    case "6":
                        await SendAndPrint(stream, BuildReserveRequest());
                        break;

                    case "7":
                        await SendAndPrint(stream, BuildCancelOrderRequest());
                        break;

                    case "8":
                        await SendAndPrint(stream, BuildPayOrderRequest());
                        break;

                    case "9":
                        await SendAndPrint(stream, new Request { Operation = "GetState" });
                        break;

                    case "10":
                        Console.WriteLine("Сброс обоих экземпляров к начальному состоянию...");
                        await SendAndPrint(stream, new Request { Operation = "ResetDatabase" });
                        break;

                    case "11":
                        await RunConcurrentDemoAsync();
                        break;

                    // ---- ЛР №5: репликация и отказоустойчивость ----

                    case "12":
                        await SendAndPrint(stream, new Request { Operation = "GetReplicationStatus" });
                        break;

                    case "13":
                        Console.WriteLine("Моделирование отказа Primary...");
                        await SendAndPrint(stream, new Request { Operation = "FailPrimary" });
                        break;

                    case "14":
                        Console.WriteLine("Восстановление Primary...");
                        await SendAndPrint(stream, new Request { Operation = "RestorePrimary" });
                        break;

                    case "15":
                        Console.WriteLine("Синхронизация после восстановления...");
                        await SendAndPrint(stream, new Request { Operation = "Synchronize" });
                        break;

                    // ---- ЛР №6: Pub/Sub события и подписчики ----

                    case "16":
                        await SendAndPrint(stream, new Request { Operation = "PubSubStatus" });
                        break;

                    case "17":
                        await SendAndPrint(stream, BuildPublishRequest());
                        break;

                    case "18":
                        await SendAndPrint(stream, BuildFailServiceRequest());
                        break;

                    case "19":
                        await SendAndPrint(stream, BuildRestoreServiceRequest());
                        break;

                    case "20":
                        Console.WriteLine("Добавление нового Subscriber (Publisher не изменяется)...");
                        await SendAndPrint(stream, BuildAddSubscriberRequest());
                        break;

                    case "21":
                        await SendAndPrint(stream, new Request { Operation = "SecondBroker" });
                        break;

                    // ---- ЛР №7: выбор лидера и консенсус ----

                    case "22":
                        await SendAndPrint(stream, new Request { Operation = "ClusterStatus" });
                        break;

                    case "23":
                        await SendAndPrint(stream, new Request { Operation = "ElectLeader" });
                        break;

                    case "24":
                        await SendAndPrint(stream, new Request { Operation = "Heartbeat" });
                        break;

                    case "25":
                        Console.Write("ID узла для отказа (1-5): ");
                        var failId = ReadInt();
                        await SendAndPrint(stream, new Request
                        {
                            Operation = "FailNode",
                            Payload = new Dictionary<string, object> { ["nodeId"] = failId }
                        });
                        break;

                    case "26":
                        Console.Write("ID узла для восстановления (1-5): ");
                        var restoreId = ReadInt();
                        await SendAndPrint(stream, new Request
                        {
                            Operation = "RestoreNode",
                            Payload = new Dictionary<string, object> { ["nodeId"] = restoreId }
                        });
                        break;

                    case "27":
                        Console.Write("Ключ параметра (например ConfigurationVersion): ");
                        var key = Console.ReadLine()?.Trim() ?? "ConfigurationVersion";
                        Console.Write("Значение (например 10): ");
                        var value = Console.ReadLine()?.Trim();
                        Console.Write("ID лидера (0 — текущий): ");
                        var leaderId = ReadInt();
                        await SendAndPrint(stream, new Request
                        {
                            Operation = "Propose",
                            Payload = new Dictionary<string, object>
                            {
                                ["key"] = key,
                                ["value"] = value,
                                ["leaderId"] = leaderId > 0 ? leaderId : 0
                            }
                        });
                        break;

                    case "28":
                        await SendAndPrint(stream, new Request { Operation = "ClusterLog" });
                        break;

                    case "29":
                        await SendAndPrint(stream, new Request { Operation = "Experiments" });
                        break;

                    default:
                        Console.WriteLine("Некорректный выбор. Попробуйте снова.\n");
                        break;
                }
            }
        }
        catch (SocketException ex)
        {
            Console.WriteLine($"Ошибка: сервер недоступен ({ex.Message})");
        }
        catch (IOException ex)
        {
            Console.WriteLine($"Ошибка сетевого взаимодействия: {ex.Message}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Ошибка: {ex.Message}");
        }
    }

    private async Task<TcpClient> ConnectWithRetryAsync(TimeSpan totalTimeout)
    {
        var deadline = DateTime.UtcNow.Add(totalTimeout);
        var attempt = 0;

        while (true)
        {
            attempt++;
            try
            {
                var client = new TcpClient();
                await client.ConnectAsync(_host, _port);
                return client;
            }
            catch (SocketException)
            {
                if (DateTime.UtcNow >= deadline)
                    throw;

                Console.WriteLine($"Попытка подключения #{attempt} не удалась, повтор через 2 сек...");
                await Task.Delay(2000);
            }
        }
    }

    private void PrintMenu()
    {
        Console.WriteLine($"--- Клиент #{_clientNumber} ---");
        Console.WriteLine("1.  Показать товары (GetProducts)");
        Console.WriteLine("2.  Показать товар (GetProduct)");
        Console.WriteLine("3.  Создать заказ с транзакцией (COMMIT)");
        Console.WriteLine("4.  Создать заказ БЕЗ транзакции");
        Console.WriteLine("5.  Создать заказ с искусственной ошибкой (ROLLBACK)");
        Console.WriteLine("6.  Зарезервировать товар (конкурентная операция под lock)");
        Console.WriteLine("7.  Отменить заказ (CancelOrder, транзакция)");
        Console.WriteLine("8.  Оплатить заказ (PayOrder, транзакция)");
        Console.WriteLine("9.  Состояние базы данных (GetState)");
        Console.WriteLine("10. Сбросить оба экземпляра (ResetDatabase)");
        Console.WriteLine("11. Автотест: 2 клиента одновременно резервируют 1 товар");
        Console.WriteLine("--- ЛР №5: репликация и отказоустойчивость ---");
        Console.WriteLine("12. Статус репликации (GetReplicationStatus)");
        Console.WriteLine("13. Моделировать отказ Primary (FailPrimary)");
        Console.WriteLine("14. Восстановить Primary (RestorePrimary)");
        Console.WriteLine("15. Синхронизация после восстановления (Synchronize)");
        Console.WriteLine("--- ЛР №6: Pub/Sub ---");
        Console.WriteLine("16. Статус Pub/Sub (Broker, подписки, журнал)");
        Console.WriteLine("17. Оpubликовать событие (Publisher → Broker → Subscriber)");
        Console.WriteLine("18. Смоделировать отказ Subscriber");
        Console.WriteLine("19. Восстановить Subscriber");
        Console.WriteLine("20. Добавить нового Subscriber (без изменения Publisher)");
        Console.WriteLine("21. Добавить второй Broker");
        Console.WriteLine("--- ЛР №7: выбор лидера и консенсус ---");
        Console.WriteLine("22. Статус кластера (ClusterStatus)");
        Console.WriteLine("23. Выбор лидера (ElectLeader)");
        Console.WriteLine("24. Проверка heartbeat (Heartbeat)");
        Console.WriteLine("25. Моделирование отказа узла (FailNode)");
        Console.WriteLine("26. Восстановление узла (RestoreNode)");
        Console.WriteLine("27. Предложение + консенсус (Propose)");
        Console.WriteLine("28. Журнал кластера (ClusterLog)");
        Console.WriteLine("29. Запуск 4 экспериментов (Experiments)");
        Console.WriteLine("0.  Выход");
        Console.Write("> ");
    }

    private Request BuildProductRequest()
    {
        Console.Write("ID товара: ");
        var productId = ReadInt();
        return new Request
        {
            Operation = "GetProduct",
            Payload = new Dictionary<string, object> { ["productId"] = productId }
        };
    }

    private Request BuildCreateOrderRequest(bool useTransaction, bool simulateError)
    {
        Console.Write("ID клиента: ");
        var customerId = ReadInt();

        var items = new List<OrderItem>();
        while (true)
        {
            Console.Write("ID товара (или 0 для завершения): ");
            var productId = ReadInt();
            if (productId == 0)
                break;

            Console.Write("Количество: ");
            var quantity = ReadInt();
            items.Add(new OrderItem { ProductId = productId, Quantity = quantity });
        }

        return new Request
        {
            Operation = "CreateOrder",
            Payload = new Dictionary<string, object>
            {
                ["customerId"] = customerId,
                ["items"] = items,
                ["useTransaction"] = useTransaction,
                ["simulateError"] = simulateError,
                ["delayMs"] = 0
            }
        };
    }

    private Request BuildReserveRequest()
    {
        Console.Write("ID товара: ");
        var productId = ReadInt();
        Console.Write("Количество: ");
        var quantity = ReadInt();
        Console.Write("Задержка в критической секции, мс (0 — без задержки): ");
        var delayMs = ReadInt();

        return new Request
        {
            Operation = "ReserveProduct",
            Payload = new Dictionary<string, object>
            {
                ["productId"] = productId,
                ["quantity"] = quantity,
                ["delayMs"] = delayMs
            }
        };
    }

    private Request BuildCancelOrderRequest()
    {
        Console.Write("ID заказа: ");
        var orderId = ReadInt();
        return new Request
        {
            Operation = "CancelOrder",
            Payload = new Dictionary<string, object> { ["orderId"] = orderId }
        };
    }

    private Request BuildPayOrderRequest()
    {
        Console.Write("ID заказа: ");
        var orderId = ReadInt();
        Console.Write("Сумма оплаты: ");
        var amount = decimal.Parse(Console.ReadLine()!.Replace(',', '.'));

        return new Request
        {
            Operation = "PayOrder",
            Payload = new Dictionary<string, object>
            {
                ["orderId"] = orderId,
                ["amount"] = amount
            }
        };
    }

    /// Демонстрация конкурентного доступа: два независимых соединения
    /// одновременно резервируют один и тот же товар.
    private async Task RunConcurrentDemoAsync()
    {
        Console.Write("ID товара: ");
        var productId = ReadInt();
        Console.Write("Количество для каждого клиента: ");
        var quantity = ReadInt();
        Console.Write("Задержка в критической секции, мс (например 3000): ");
        var delayMs = ReadInt();

        Console.WriteLine("\n=== Два клиента одновременно выполняют ReserveProduct ===");

        var task1 = SendInNewConnectionAsync(BuildReservePayload(productId, quantity, delayMs), "Client A");
        var task2 = SendInNewConnectionAsync(BuildReservePayload(productId, quantity, delayMs), "Client B");

        var results = await Task.WhenAll(task1, task2);

        Console.WriteLine("\n--- Результаты ---");
        Console.WriteLine($"{results[0].tag}: Success={results[0].response.Success}, {results[0].response.Message}");
        Console.WriteLine($"{results[1].tag}: Success={results[1].response.Success}, {results[1].response.Message}");

        var successCount = results.Count(r => r.response.Success);
        Console.WriteLine(successCount == 1
            ? "Корректно: ресурс получил ровно один клиент.\n"
            : $"ВНИМАНИЕ: успешных операций {successCount} при одном ресурсе.\n");
    }

    private static Dictionary<string, object> BuildReservePayload(int productId, int quantity, int delayMs)
        => new()
        {
            ["productId"] = productId,
            ["quantity"] = quantity,
            ["delayMs"] = delayMs
        };

    private async Task<(string tag, Response response)> SendInNewConnectionAsync(
        Dictionary<string, object> payload,
        string tag)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(_host, _port);
        using var stream = client.GetStream();

        var request = new Request { Operation = "ReserveProduct", Payload = payload };
        return (tag, await SendRequestAsync(stream, request));
    }

    private async Task SendAndPrint(NetworkStream stream, Request request)
    {
        var response = await SendRequestAsync(stream, request);
        PrintResponse(response);
    }

    private async Task<Response> SendRequestAsync(NetworkStream stream, Request request)
    {
        var json = JsonSerializer.Serialize(request, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        var bytes = Encoding.UTF8.GetBytes(json);
        await stream.WriteAsync(bytes, 0, bytes.Length);

        var buffer = new byte[65536];
        int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length);
        var responseJson = Encoding.UTF8.GetString(buffer, 0, bytesRead);

        return JsonSerializer.Deserialize<Response>(responseJson, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? new Response { Success = false, Message = "Пустой ответ сервера" };
    }

    private Request BuildPublishRequest()
    {
        Console.Write("Тип события (OrderCreated/OrderCancelled/PaymentCompleted/StockUpdated): ");
        var type = Console.ReadLine()?.Trim() ?? "OrderCreated";
        Console.Write("EntityId (ID заказа/товара, 0 — не указан): ");
        var entityId = ReadInt();

        return new Request
        {
            Operation = "Publish",
            Payload = new Dictionary<string, object>
            {
                ["eventType"] = type,
                ["entityId"] = entityId,
                ["OrderId"] = entityId
            }
        };
    }

    private Request BuildFailServiceRequest()
    {
        Console.Write("Имя Subscriber для отказа (Logger/StockService/NotificationService/AnalyticsService): ");
        var service = Console.ReadLine()?.Trim() ?? "StockService";
        return new Request
        {
            Operation = "FailService",
            Payload = new Dictionary<string, object> { ["service"] = service }
        };
    }

    private Request BuildRestoreServiceRequest()
    {
        Console.Write("Имя Subscriber для восстановления: ");
        var service = Console.ReadLine()?.Trim() ?? "StockService";
        return new Request
        {
            Operation = "RestoreService",
            Payload = new Dictionary<string, object> { ["service"] = service }
        };
    }

    private Request BuildAddSubscriberRequest()
    {
        Console.Write("Имя нового Subscriber (Logger/StockService/NotificationService/AnalyticsService): ");
        var service = Console.ReadLine()?.Trim() ?? "NotificationService";
        Console.Write("Типы событий через запятую (по умолчанию OrderCreated): ");
        var typesInput = Console.ReadLine()?.Trim();
        var types = string.IsNullOrEmpty(typesInput) ? "OrderCreated" : typesInput;

        return new Request
        {
            Operation = "AddSubscriber",
            Payload = new Dictionary<string, object>
            {
                ["service"] = service,
                ["eventTypes"] = types.Split(',').Select(s => s.Trim()).ToList()
            }
        };
    }

    private static void PrintResponse(Response response)
    {
        Console.WriteLine("\n--- Ответ сервера ---");
        Console.WriteLine($"Успех: {response.Success}");
        Console.WriteLine($"Сообщение: {response.Message}");

        if (response.Data != null)
        {
            Console.WriteLine($"Данные: {JsonSerializer.Serialize(response.Data, new JsonSerializerOptions { WriteIndented = true })}");
        }

        if (response.Events.Any())
            Console.WriteLine($"События: {string.Join(", ", response.Events)}");

        Console.WriteLine("---------------------\n");
    }

    private static int ReadInt()
    {
        while (true)
        {
            var line = Console.ReadLine();
            if (int.TryParse(line, out var value))
                return value;
            Console.Write("Введите целое число: ");
        }
    }
}

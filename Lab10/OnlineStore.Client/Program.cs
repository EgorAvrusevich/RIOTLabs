namespace OnlineStore.Client;

class Program
{
    static async Task Main(string[] args)
    {
        // Номер клиента передаётся аргументом: dotnet run -- 1
        // Адрес сервера берётся из переменных окружения ONLINESTORE_HOST / ONLINESTORE_PORT
        var clientNumber = args.Length > 0 && int.TryParse(args[0], out var n) ? n : 1;

        var app = new ClientApp(clientNumber: clientNumber);
        await app.RunAsync();
    }
}

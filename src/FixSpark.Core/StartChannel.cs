using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;

namespace FixSpark.Core;

/// <summary>
/// Drugie uruchomienie oddaje swoje argumenty pierwszemu przez potok, do którego ma dostęp tylko to konto Windows.
/// Wiadomość: długość (4 bajty) i JSON <see cref="Message"/>; odpowiedź: jeden bajt, gdy okno je przyjęło.
/// </summary>
public static class StartChannel
{
    // Wiersz poleceń Windows ma do 32 767 znaków, a znak w JSON zajmuje do 6 bajtów.
    private const int MaxBytes = 256 * 1024;

    private const byte Accepted = 1;

    /// <summary>Gdy drugie uruchomienie nic nie napisze albo okno nie odpowiada.</summary>
    private static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(4);

    /// <summary>Przyjmuje argumenty kolejnych uruchomień, aż do przerwania. Nie kończy się wyjątkiem.</summary>
    /// <param name="receive">Przekazuje argumenty do okna; po przerwaniu nie może już niczego pokazać.</param>
    /// <param name="limit">Ile może trwać jedno połączenie.</param>
    public static async Task ListenAsync(
        string name, Func<StartArguments, CancellationToken, Task> receive, CancellationToken cancellationToken, TimeSpan? limit = null)
    {
        NamedPipeServerStream? next = null;
        try
        {
            while (true)
            {
                try
                {
                    await using var pipe = next ?? Create(name);
                    next = null;
                    await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                    // Kolejne uruchomienie już może się łączyć i czekać na swoją kolej.
                    next = Create(name);
                    await AnswerAsync(pipe, receive, limit ?? DefaultLimit, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Zamykanie programu.
        }
        finally
        {
            next?.Dispose();
        }
    }

    /// <summary>Oddaje argumenty działającemu FixSparkowi.</summary>
    /// <param name="limit">Ile czekać łącznie.</param>
    /// <param name="connectLimit">Ile czekać na samo połączenie; domyślnie tyle co na całość.</param>
    /// <param name="connected">Wywoływane po połączeniu, przed wysłaniem.</param>
    /// <returns>Prawda tylko wtedy, gdy okno potwierdziło.</returns>
    public static async Task<bool> SendAsync(
        string name, StartArguments arguments, TimeSpan limit, TimeSpan? connectLimit = null, Action<NamedPipeClientStream>? connected = null)
    {
        using var stop = new CancellationTokenSource(limit);
        var clock = Stopwatch.StartNew();
        try
        {
            await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(connectLimit ?? limit, stop.Token).ConfigureAwait(false);
            connected?.Invoke(pipe);

            // Okno ma trochę mniej czasu niż to uruchomienie: po komunikacie, że się nie udało, dane nie mogą się już pojawić.
            var json = JsonSerializer.SerializeToUtf8Bytes(new Message(arguments, Environment.TickCount64 + (long)(limit - clock.Elapsed).TotalMilliseconds * 4 / 5));
            var message = new byte[4 + json.Length];
            BinaryPrimitives.WriteInt32LittleEndian(message, json.Length);
            json.CopyTo(message, 4);
            await pipe.WriteAsync(message, stop.Token).ConfigureAwait(false);

            var answer = new byte[1];
            return await pipe.ReadAsync(answer, stop.Token).ConfigureAwait(false) == 1 && answer[0] == Accepted;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <param name="Deadline">Do kiedy tamto uruchomienie czeka, według <see cref="Environment.TickCount64"/>, wspólnego dla całego komputera.</param>
    private sealed record Message(StartArguments? Arguments, long Deadline);

    private static NamedPipeServerStream Create(string name) => new(
        name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private static async Task AnswerAsync(
        NamedPipeServerStream pipe, Func<StartArguments, CancellationToken, Task> receive, TimeSpan limit, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(limit);
        try
        {
            var length = new byte[4];
            await pipe.ReadExactlyAsync(length, stop.Token).ConfigureAwait(false);
            if (BinaryPrimitives.ReadInt32LittleEndian(length) is not (> 0 and <= MaxBytes and var size))
            {
                return;
            }

            var json = new byte[size];
            await pipe.ReadExactlyAsync(json, stop.Token).ConfigureAwait(false);
            if (JsonSerializer.Deserialize<Message>(json) is not { Arguments: { } arguments } message
                || message.Deadline - Environment.TickCount64 is not (> 0 and <= int.MaxValue and var left))
            {
                return;
            }

            // Tamto uruchomienie mogło czekać w kolejce tak długo, że już się poddało.
            stop.CancelAfter(TimeSpan.FromMilliseconds(Math.Min(left, limit.TotalMilliseconds)));
            await receive(arguments, stop.Token).ConfigureAwait(false);
            await pipe.WriteAsync(new[] { Accepted }, stop.Token).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Zła wiadomość, zerwane połączenie, minął czas albo okno zgłosiło błąd. Bez potwierdzenia
            // drugie uruchomienie samo powie, że się nie udało, a to ma dalej słuchać.
        }
    }
}

using System.Runtime.CompilerServices;
using System.Text;

namespace ChatGPTWebSdk.Protocol;

internal static class BoundedLines
{
    // StreamReader.ReadLineAsync allocates the entire line before an application can check its size.
    internal static async IAsyncEnumerable<string> ReadAsync(TextReader reader, int maxCharacters,
        [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCharacters);
        var buffer = new char[4096];
        var line = new StringBuilder();
        bool afterCr = false;
        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0) break;
            int start = 0;
            for (int i = 0; i < read; i++)
            {
                char c = buffer[i];
                if (afterCr && c == '\n') { afterCr = false; start++; continue; }
                afterCr = c == '\r';
                if (!afterCr && c != '\n') continue;
                Append(i);
                ct.ThrowIfCancellationRequested();
                yield return line.ToString();
                line.Clear();
                start = i + 1;
            }
            Append(read);

            void Append(int end)
            {
                if (end - start > maxCharacters - line.Length)
                    throw new SdkException("The stream line exceeds the configured limit.", "event_too_large");
                line.Append(buffer, start, end - start);
            }
        }
        if (line.Length != 0) yield return line.ToString();
    }
}

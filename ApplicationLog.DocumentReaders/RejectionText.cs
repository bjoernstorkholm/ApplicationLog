namespace Applications;

internal static class RejectionText
{
    private static readonly HashSet<string> Markers = new(StringComparer.OrdinalIgnoreCase)
    {
        "afvist", "afviste", "afvisning", "afslag", "afslaget", "rejected", "rejection", "declined"
    };

    internal static bool ContainsMarker(Stream stream)
    {
        using StreamReader reader = new(stream);
        char[] buffer = new char[4096];
        Span<char> word = stackalloc char[16];
        int length = 0;
        int count;
        while ((count = reader.Read(buffer)) > 0)
        {
            foreach (char character in buffer.AsSpan(0, count))
            {
                if (char.IsLetterOrDigit(character) || character == '_')
                {
                    if (length < word.Length)
                        word[length++] = character;
                }
                else
                {
                    if (length > 0 && Markers.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word[..length]))
                        return true;

                    length = 0;
                }
            }
        }

        return length > 0 && Markers.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word[..length]);
    }
}
using System.Buffers.Binary;
using System.Text;

namespace Wino.Mail.Translation.Text;

/// <summary>A token of an encoded text and the UTF-16 range of the original text it came from.</summary>
internal readonly record struct PieceSpan(int Id, int Start, int End);

/// <summary>
/// SentencePiece unigram model read from its protobuf ".spm" file: the precompiled character map normalizer
/// (a darts-clone double array), Viterbi segmentation, and decoding. Written from the descriptions in
/// google/sentencepiece (normalizer.cc, unigram_model.cc, sentencepiece_model.proto).
/// </summary>
internal sealed class SentencePiece
{
    private const string SpaceSymbol = "▁";
    private const float UnknownPenalty = 10f;

    private enum PieceType { Normal = 1, Unknown = 2, Control = 3, UserDefined = 4, Unused = 5, Byte = 6 }

    private readonly string[] _pieces;
    private readonly float[] _scores;
    private readonly PieceType[] _types;
    private readonly Dictionary<string, int> _pieceIds = new(StringComparer.Ordinal);
    private readonly int _maxPieceLength;
    private readonly float _unknownScore;
    private readonly uint[] _charsMapTrie = [];
    private readonly byte[] _charsMapStrings = [];
    private readonly bool _addDummyPrefix = true;
    private readonly bool _removeExtraWhitespaces = true;
    private readonly bool _escapeWhitespaces = true;
    private readonly bool _byteFallback;
    private readonly int[] _byteIds = new int[256];

    public int UnknownId { get; }

    public int EndOfSentenceId { get; }

    public int VocabularySize => _pieces.Length;

    public SentencePiece(ReadOnlySpan<byte> proto)
    {
        var pieces = new List<(string Piece, float Score, PieceType Type)>();
        var reader = new ProtoReader(proto);
        while (reader.Next(out var field, out var wire))
        {
            if (field == 1 && wire == 2)
                pieces.Add(ReadPiece(reader.ReadBytes()));
            else if (field == 2 && wire == 2)
                _byteFallback = ReadByteFallback(reader.ReadBytes());
            else if (field == 3 && wire == 2)
                ReadNormalizer(reader.ReadBytes(), ref _charsMapTrie, ref _charsMapStrings, ref _addDummyPrefix, ref _removeExtraWhitespaces, ref _escapeWhitespaces);
            else
                reader.Skip(wire);
        }

        _pieces = new string[pieces.Count];
        _scores = new float[pieces.Count];
        _types = new PieceType[pieces.Count];
        var minScore = float.MaxValue;
        UnknownId = -1;
        EndOfSentenceId = -1;
        for (var i = 0; i < pieces.Count; i++)
        {
            (_pieces[i], _scores[i], _types[i]) = pieces[i];
            if (_types[i] is PieceType.Normal or PieceType.UserDefined or PieceType.Unused)
            {
                _pieceIds.TryAdd(_pieces[i], i);
                _maxPieceLength = Math.Max(_maxPieceLength, _pieces[i].Length);
            }

            if (_types[i] == PieceType.Normal)
                minScore = Math.Min(minScore, _scores[i]);
            else if (_types[i] == PieceType.Unknown)
                UnknownId = i;
            else if (_types[i] == PieceType.Control && _pieces[i] == "</s>")
                EndOfSentenceId = i;
            else if (_types[i] == PieceType.Byte && _pieces[i].Length == 6)
                _byteIds[ByteValue(_pieces[i])] = i;
        }

        if (UnknownId < 0 || EndOfSentenceId < 0)
            throw new InvalidDataException("The SentencePiece model has no <unk> or </s> piece.");
        _unknownScore = minScore - UnknownPenalty;
    }

    /// <summary>Encodes <paramref name="text"/>; each token keeps the range of <paramref name="text"/> it covers.</summary>
    public List<PieceSpan> Encode(string text)
    {
        var (normalized, origin) = Normalize(text);
        var result = new List<PieceSpan>();
        if (normalized.Length == 0)
            return result;

        // Best segmentation ending at each UTF-16 position of the normalized text.
        var n = normalized.Length;
        var bestScore = new float[n + 1];
        var bestStart = new int[n + 1];
        var bestId = new int[n + 1];
        var lookup = _pieceIds.GetAlternateLookup<ReadOnlySpan<char>>();
        Array.Fill(bestStart, -1);
        bestStart[0] = 0;
        for (var start = 0; start < n; start = NextChar(normalized, start))
        {
            if (bestStart[start] < 0)
                continue;
            var charEnd = NextChar(normalized, start);
            var coversChar = false;
            var limit = Math.Min(n, start + _maxPieceLength);
            for (var end = charEnd; end <= limit; end = end < n ? NextChar(normalized, end) : end + 1)
            {
                if (!lookup.TryGetValue(normalized.AsSpan(start, end - start), out var id) || _types[id] == PieceType.Unused)
                    continue;
                var score = bestScore[start] + (_types[id] == PieceType.UserDefined ? 0.1f * (end - start - 1) : _scores[id]);
                if (bestStart[end] < 0 || score > bestScore[end])
                    (bestScore[end], bestStart[end], bestId[end]) = (score, start, id);
                coversChar |= end == charEnd;
            }

            if (!coversChar)
            {
                var score = bestScore[start] + _unknownScore;
                if (bestStart[charEnd] < 0 || score > bestScore[charEnd])
                    (bestScore[charEnd], bestStart[charEnd], bestId[charEnd]) = (score, start, UnknownId);
            }
        }

        // An unknown character becomes the UTF-8 bytes of its normalized form when the model has byte pieces; else a run of
        // unknown characters is one unknown token.
        for (var end = n; end > 0; end = bestStart[end])
        {
            var piece = new PieceSpan(bestId[end], origin[bestStart[end]], origin[end]);
            if (piece.Id != UnknownId)
                result.Add(piece);
            else if (_byteFallback)
                result.AddRange(Encoding.UTF8.GetBytes(normalized[bestStart[end]..end]).Reverse().Select(b => piece with { Id = _byteIds[b] }));
            else if (result.Count > 0 && result[^1].Id == UnknownId)
                result[^1] = result[^1] with { Start = piece.Start };
            else
                result.Add(piece);
        }

        result.Reverse();

        return result;
    }

    /// <summary>Decodes ids to text; <paramref name="spans"/> receives, for each id, the range of its text in the result.</summary>
    public string Decode(ReadOnlySpan<int> ids, List<(int Start, int End)>? spans = null)
    {
        var builder = new StringBuilder();
        var pending = new List<byte>();
        spans?.Clear();
        for (var i = 0; i < ids.Length; i++)
        {
            var id = ids[i];
            if (_types[id] == PieceType.Byte)
            {
                pending.Add(ByteValue(_pieces[id]));
                spans?.Add(default);
                continue;
            }

            FlushBytes(builder, pending, spans, i);
            var start = builder.Length;
            if (_types[id] == PieceType.Control)
            {
                spans?.Add((start, start));
                continue;
            }

            var piece = _types[id] == PieceType.Unknown ? " ⁇ " : _pieces[id];
            if (builder.Length == 0 && piece.StartsWith(SpaceSymbol, StringComparison.Ordinal))
                piece = piece[SpaceSymbol.Length..];
            builder.Append(piece.Replace(SpaceSymbol, " ", StringComparison.Ordinal));
            var tokenStart = start;
            while (tokenStart < builder.Length && builder[tokenStart] == ' ')
                tokenStart++;
            spans?.Add((tokenStart, builder.Length));
        }

        FlushBytes(builder, pending, spans, ids.Length);
        return builder.ToString();
    }

    // Consecutive byte pieces decode together; each of them covers the whole decoded text.
    private static void FlushBytes(StringBuilder builder, List<byte> pending, List<(int Start, int End)>? spans, int next)
    {
        if (pending.Count == 0)
            return;
        var start = builder.Length;
        builder.Append(Encoding.UTF8.GetString([.. pending]));
        if (spans is not null)
            for (var k = next - pending.Count; k < next; k++)
                spans[k] = (start, builder.Length);
        pending.Clear();
    }

    private static bool ReadByteFallback(ReadOnlySpan<byte> trainerSpec)
    {
        var reader = new ProtoReader(trainerSpec);
        var fallback = false;
        while (reader.Next(out var field, out var wire))
        {
            if (field == 35 && wire == 0)
                fallback = reader.ReadVarint() != 0;
            else
                reader.Skip(wire);
        }

        return fallback;
    }

    /// <summary>
    /// Applies the precompiled character map, collapses white space and adds the dummy prefix. Returns the
    /// normalized text and, for each of its positions (plus the end), the position in <paramref name="text"/>.
    /// </summary>
    private (string Normalized, int[] Origin) Normalize(string text)
    {
        var utf8 = Encoding.UTF8.GetBytes(text);
        var byteToChar = new int[utf8.Length + 1];
        for (int c = 0, b = 0; c < text.Length; c++)
        {
            var len = char.IsHighSurrogate(text[c]) && c + 1 < text.Length ? 4 : Encoding.UTF8.GetByteCount(text.AsSpan(c, 1));
            for (var k = 0; k < len; k++)
                byteToChar[b + k] = c;
            b += len;
            if (len == 4)
                c++;
        }

        byteToChar[utf8.Length] = text.Length;

        var output = new StringBuilder(text.Length + 4);
        var origin = new List<int>(text.Length + 4);
        var space = _escapeWhitespaces ? SpaceSymbol : " ";
        var pos = 0;
        if (_removeExtraWhitespaces)
        {
            while (pos < utf8.Length)
            {
                var (replacement, consumed) = NormalizePrefix(utf8, pos);
                if (replacement != " ")
                    break;
                pos += consumed;
            }
        }

        if (pos == utf8.Length)
            return ("", [0]);

        if (_addDummyPrefix)
        {
            output.Append(space);
            origin.Add(byteToChar[pos]);
        }

        var previousSpace = _removeExtraWhitespaces;
        while (pos < utf8.Length)
        {
            var (replacement, consumed) = NormalizePrefix(utf8, pos);
            var piece = replacement.AsSpan();
            while (previousSpace && piece.Length > 0 && piece[0] == ' ')
                piece = piece[1..];
            if (piece.Length > 0)
            {
                foreach (var ch in piece)
                {
                    if (ch == ' ')
                        output.Append(space);
                    else
                        output.Append(ch);
                    origin.Add(byteToChar[pos]);
                }

                previousSpace = piece[^1] == ' ';
            }

            pos += consumed;
            if (!_removeExtraWhitespaces)
                previousSpace = false;
        }

        var end = text.Length;
        if (_removeExtraWhitespaces)
        {
            while (output.Length > 0 && output[^1] == space[0])
            {
                end = origin[^1];
                output.Length--;
                origin.RemoveAt(origin.Count - 1);
            }
        }

        origin.Add(end);
        return (output.ToString(), [.. origin]);
    }

    private (string Replacement, int Consumed) NormalizePrefix(byte[] input, int pos)
    {
        var (length, value) = LongestCharsMapMatch(input, pos);
        if (length > 0 && value < _charsMapStrings.Length)
        {
            var stop = Array.IndexOf(_charsMapStrings, (byte)0, value);
            return (Encoding.UTF8.GetString(_charsMapStrings, value, (stop < 0 ? _charsMapStrings.Length : stop) - value), length);
        }

        var charLength = Utf8CharLength(input, pos);
        return charLength == 0 ? ("�", 1) : (Encoding.UTF8.GetString(input, pos, charLength), charLength);
    }

    // darts-clone unit: bit 8 = has leaf, low 31 bits = value, label = bits 0..7 and 31, offset encoded in bits 10..31.
    private (int Length, int Value) LongestCharsMapMatch(byte[] key, int pos)
    {
        if (_charsMapTrie.Length == 0)
            return (0, 0);
        int bestLength = 0, bestValue = 0;
        uint nodePos = 0;
        var unit = _charsMapTrie[0];
        nodePos ^= Offset(unit);
        for (var i = pos; i < key.Length; i++)
        {
            nodePos ^= key[i];
            if (nodePos >= _charsMapTrie.Length)
                break;
            unit = _charsMapTrie[nodePos];
            if ((unit & ((1u << 31) | 0xFF)) != key[i])
                break;
            nodePos ^= Offset(unit);
            if (((unit >> 8) & 1) == 1 && nodePos < _charsMapTrie.Length)
                (bestLength, bestValue) = (i + 1 - pos, (int)(_charsMapTrie[nodePos] & 0x7FFFFFFF));
        }

        return (bestLength, bestValue);

        static uint Offset(uint u) => (u >> 10) << (int)((u & (1u << 9)) >> 6);
    }

    private static int Utf8CharLength(byte[] s, int pos)
    {
        var b = s[pos];
        var len = b < 0x80 ? 1 : (b & 0xE0) == 0xC0 ? 2 : (b & 0xF0) == 0xE0 ? 3 : (b & 0xF8) == 0xF0 ? 4 : 0;
        if (len == 0 || pos + len > s.Length)
            return 0;
        for (var k = 1; k < len; k++)
            if ((s[pos + k] & 0xC0) != 0x80)
                return 0;
        return len;
    }

    // Byte pieces are written "<0xAB>".
    private static byte ByteValue(string piece) => Convert.ToByte(piece[3..5], 16);

    private static int NextChar(string s, int i) => i + (char.IsHighSurrogate(s[i]) && i + 1 < s.Length ? 2 : 1);

    private static (string, float, PieceType) ReadPiece(ReadOnlySpan<byte> data)
    {
        var piece = "";
        var score = 0f;
        var type = PieceType.Normal;
        var reader = new ProtoReader(data);
        while (reader.Next(out var field, out var wire))
        {
            switch (field, wire)
            {
                case (1, 2): piece = Encoding.UTF8.GetString(reader.ReadBytes()); break;
                case (2, 5): score = reader.ReadFloat(); break;
                case (3, 0): type = (PieceType)reader.ReadVarint(); break;
                default: reader.Skip(wire); break;
            }
        }

        return (piece, score, type);
    }

    private static void ReadNormalizer(ReadOnlySpan<byte> data, ref uint[] trie, ref byte[] strings, ref bool dummyPrefix, ref bool removeExtra, ref bool escape)
    {
        var reader = new ProtoReader(data);
        while (reader.Next(out var field, out var wire))
        {
            switch (field, wire)
            {
                case (2, 2):
                    var blob = reader.ReadBytes();
                    var trieSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(blob);
                    if (trieSize < 1024 || trieSize % 1024 != 0 || trieSize >= blob.Length - 4)
                        throw new InvalidDataException("Invalid SentencePiece character map.");
                    trie = new uint[trieSize / 4];
                    for (var i = 0; i < trie.Length; i++)
                        trie[i] = BinaryPrimitives.ReadUInt32LittleEndian(blob[(4 + i * 4)..]);
                    strings = blob[(4 + trieSize)..].ToArray();
                    break;
                case (3, 0): dummyPrefix = reader.ReadVarint() != 0; break;
                case (4, 0): removeExtra = reader.ReadVarint() != 0; break;
                case (5, 0): escape = reader.ReadVarint() != 0; break;
                default: reader.Skip(wire); break;
            }
        }
    }

    private ref struct ProtoReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _pos;

        public bool Next(out int field, out int wire)
        {
            if (_pos >= _data.Length)
            {
                field = wire = 0;
                return false;
            }

            var key = ReadVarint();
            field = (int)(key >> 3);
            wire = (int)(key & 7);
            return true;
        }

        public ulong ReadVarint()
        {
            ulong value = 0;
            for (var shift = 0; ; shift += 7)
            {
                var b = _data[_pos++];
                value |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80)
                    return value;
            }
        }

        public float ReadFloat()
        {
            var v = BinaryPrimitives.ReadSingleLittleEndian(_data[_pos..]);
            _pos += 4;
            return v;
        }

        public ReadOnlySpan<byte> ReadBytes()
        {
            var len = checked((int)ReadVarint());
            var span = _data.Slice(_pos, len);
            _pos += len;
            return span;
        }

        public void Skip(int wire)
        {
            switch (wire)
            {
                case 0: ReadVarint(); break;
                case 1: _pos += 8; break;
                case 2: ReadBytes(); break;
                case 5: _pos += 4; break;
                default: throw new InvalidDataException("Unsupported protobuf wire type.");
            }
        }
    }
}

using System.Buffers.Binary;

namespace Wino.Mail.Translation.Marian;

/// <summary>
/// Binary lexical shortlist (marian-dev src/data/shortlist.cpp): header (magic, checksum, firstNum, bestNum,
/// offset count, list length), one offset per source word, then the target word ids of every source word.
/// The candidate target words of a sentence are the firstNum most frequent ones plus those listed for its source words.
/// </summary>
internal sealed class Shortlist
{
    private const ulong Magic = 0xF11A48D5013417F5;

    private readonly ulong[] _offsets;
    private readonly uint[] _words;
    private readonly int _firstNum;

    public long SizeInBytes => _offsets.Length * 8L + _words.Length * 4L;

    public Shortlist(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length < 48 || BinaryPrimitives.ReadUInt64LittleEndian(data) != Magic)
            throw new InvalidDataException("Not a binary Marian shortlist.");
        _firstNum = checked((int)BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(16)));
        var offsetCount = checked((int)BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(32)));
        var wordCount = checked((int)BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(40)));
        if (offsetCount > data.Length / 8 || wordCount > data.Length / 4 || 48L + offsetCount * 8L + wordCount * 4L != data.Length)
            throw new InvalidDataException("Shortlist size does not match its header.");

        _offsets = new ulong[offsetCount];
        for (var i = 0; i < offsetCount; i++)
            _offsets[i] = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(48 + i * 8));
        _words = new uint[wordCount];
        var start = 48 + offsetCount * 8;
        for (var i = 0; i < wordCount; i++)
            _words[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + i * 4));
        for (var i = 0; i < offsetCount; i++)
            if (_offsets[i] > (ulong)wordCount || (i > 0 && _offsets[i] < _offsets[i - 1]))
                throw new InvalidDataException("Corrupted shortlist offsets.");
        if (offsetCount == 0 || _offsets[^1] != (ulong)wordCount)
            throw new InvalidDataException("Corrupted shortlist offsets.");
    }

    /// <summary>Sorted target ids allowed for a source sentence; with a shared vocabulary the source ids themselves too.</summary>
    public int[] Generate(ReadOnlySpan<int> source, int vocabularySize, bool sharedVocabulary)
    {
        var selected = new bool[vocabularySize];
        for (var i = 0; i < _firstNum && i < vocabularySize; i++)
            selected[i] = true;
        foreach (var word in source)
        {
            if (sharedVocabulary)
                selected[word] = true;
            if (word + 1 >= _offsets.Length)
                continue;
            for (var j = _offsets[word]; j < _offsets[word + 1]; j++)
            {
                var target = _words[j];
                if (target < vocabularySize)
                    selected[target] = true;
            }
        }

        var result = new List<int>(_firstNum * 2);
        for (var i = 0; i < vocabularySize; i++)
            if (selected[i])
                result.Add(i);
        return [.. result];
    }
}

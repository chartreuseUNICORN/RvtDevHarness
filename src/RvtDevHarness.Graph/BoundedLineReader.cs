using System;
using System.IO;
using System.Text;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Graph
{
    /// <summary>
    /// A line reader over a UTF-8 stream with a hard cap on one line's size (WP-KG.2b). The batch format never
    /// capped a line, so a hostile or corrupt file could make <see cref="StreamReader.ReadLine"/> allocate
    /// without limit; this reader accumulates at most <c>maxLineBytes</c> (plus one pending carriage return) and
    /// throws a <see cref="GraphFormatException"/> the moment a line grows past it, without reading further.
    /// Only <see cref="ReadLine"/> is supported (it is all <see cref="GraphBatchReader"/> uses); every other read
    /// member throws <see cref="NotSupportedException"/>. Decoding is strict UTF-8 without BOM handling.
    /// </summary>
    public sealed class BoundedLineReader : TextReader
    {
        public const int DefaultMaxLineBytes = 1048576;

        private const int ChunkSize = 65536;
        private const byte Lf = (byte)'\n';
        private const byte Cr = (byte)'\r';

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private readonly Stream _stream;
        private readonly long _maxLineBytes;
        private readonly bool _leaveOpen;
        private readonly byte[] _chunk = new byte[ChunkSize];
        private int _chunkPos;
        private int _chunkLen;
        private byte[] _line = new byte[256];
        private int _lineLen;
        private int _lineNumber;
        private bool _eof;
        private string? _faultMessage;
        private int _faultLine;

        public BoundedLineReader(Stream stream, int maxLineBytes = DefaultMaxLineBytes, bool leaveOpen = false)
        {
            if (stream is null) throw new ArgumentNullException(nameof(stream));
            if (maxLineBytes < 1) throw new ArgumentOutOfRangeException(nameof(maxLineBytes));
            _stream = stream;
            _maxLineBytes = maxLineBytes;
            _leaveOpen = leaveOpen;
        }

        /// <summary>The 1-based physical number of the last line returned (blank lines count); 0 before the first.</summary>
        public int LineNumber => _lineNumber;

        public override string? ReadLine()
        {
            if (_faultMessage != null) throw new GraphFormatException(_faultMessage, _faultLine);

            var current = _lineNumber + 1;
            _lineLen = 0;
            while (true)
            {
                if (_chunkPos >= _chunkLen)
                {
                    if (_eof) return FinishTail(current);
                    _chunkLen = _stream.Read(_chunk, 0, ChunkSize);
                    _chunkPos = 0;
                    if (_chunkLen <= 0)
                    {
                        _chunkLen = 0;
                        _eof = true;
                        return FinishTail(current);
                    }
                }

                var segment = new ReadOnlySpan<byte>(_chunk, _chunkPos, _chunkLen - _chunkPos);
                var lf = segment.IndexOf(Lf);
                var take = lf < 0 ? segment.Length : lf;
                var total = (long)_lineLen + take;
                if (total > _maxLineBytes)
                {
                    // One extra byte is tolerated only when it is the carriage return of a "\r\n" terminator.
                    var last = take > 0 ? segment[take - 1] : (_lineLen > 0 ? _line[_lineLen - 1] : (byte)0);
                    if (!(total == _maxLineBytes + 1 && last == Cr)) throw Fault("line exceeds " + _maxLineBytes + " bytes", current);
                }

                EnsureCapacity((int)total);
                segment.Slice(0, take).CopyTo(new Span<byte>(_line, _lineLen, take));
                _lineLen = (int)total;

                if (lf >= 0)
                {
                    _chunkPos += take + 1;
                    var length = _lineLen;
                    if (length > 0 && _line[length - 1] == Cr) length--;
                    return Decode(length, current);
                }

                _chunkPos = _chunkLen;
            }
        }

        public override int Peek()
        {
            throw new NotSupportedException();
        }

        public override int Read()
        {
            throw new NotSupportedException();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_leaveOpen) _stream.Dispose();
            base.Dispose(disposing);
        }

        private string? FinishTail(int current)
        {
            if (_lineLen == 0) return null;
            // One trailing carriage return is stripped here too (as before a line feed), so a trailing CR at end of
            // input reads as "a"; the cap is checked on what is left.
            var length = _lineLen;
            if (_line[length - 1] == Cr) length--;
            if (length > _maxLineBytes) throw Fault("line exceeds " + _maxLineBytes + " bytes", current);
            return Decode(length, current);
        }

        private string Decode(int length, int current)
        {
            string text;
            try
            {
                text = StrictUtf8.GetString(_line, 0, length);
            }
            catch (DecoderFallbackException)
            {
                throw Fault("invalid UTF-8", current);
            }

            _lineLen = 0;
            _lineNumber = current;
            return text;
        }

        private void EnsureCapacity(int needed)
        {
            if (needed <= _line.Length) return;
            var size = (long)_line.Length;
            while (size < needed) size *= 2;
            if (size > _maxLineBytes + 1) size = _maxLineBytes + 1;
            if (size > 0x7FFFFFC7) size = 0x7FFFFFC7;
            Array.Resize(ref _line, (int)size);
        }

        private GraphFormatException Fault(string message, int lineNumber)
        {
            _faultMessage = message;
            _faultLine = lineNumber;
            return new GraphFormatException(message, lineNumber);
        }
    }
}

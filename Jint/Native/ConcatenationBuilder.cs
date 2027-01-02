using System.Runtime.CompilerServices;
using System.Text;
using Jint.Runtime;
using Jint.Runtime.Interpreter;

namespace Jint.Native;

/// <summary>
/// Joins the parts of one string, in the order they are evaluated: text and numbers go into one pooled buffer, and a
/// string of at least <see cref="JsString.MinDeferredConcatenationLength"/> characters is joined through
/// <see cref="JsString.Concat"/> without copying it. The caller converts each part to a primitive, and disposes the builder.
/// </summary>
/// <remarks>
/// Copying a long part would make a template that accumulates (<c>s = `${s}x`</c>) copy its accumulator on every
/// evaluation, so n evaluations would cost O(n^2) where the same loop written with <c>+</c> is linear (issue #4460).
/// </remarks>
internal ref struct ConcatenationBuilder
{
    private readonly EvaluationContext _context;
    private readonly int _precedingLength;

    // The result is _deferred followed by the text of _buffer from _pending on; what is before that is part of _deferred
    // already. _offset is the length of _deferred minus _pending, so the result is _offset + _buffer.Length long.
    private ValueStringBuilder _buffer;
    private JsString? _deferred;
    private int _pending;
    private long _offset;

    /// <param name="context">The context of the running script.</param>
    /// <param name="precedingLength">The length of a first part that the caller holds, which counts for the length limit.</param>
    public ConcatenationBuilder(EvaluationContext context, int precedingLength = 0)
    {
        _context = context;
        _precedingLength = precedingLength;
        _buffer = default;
        _deferred = null;
        _pending = 0;
        _offset = 0;
    }

    /// <summary>The long part joined so far, which comes before <see cref="Text"/>; null while there is none.</summary>
    public readonly JsString? Deferred => _deferred;

    /// <summary>The text after <see cref="Deferred"/>, valid until the next part is added.</summary>
    public readonly ReadOnlySpan<char> Text => _buffer.AsSpan(_pending);

    /// <summary>Starts from what a builder held when its expression suspended.</summary>
    public void Restore(JsString? deferred, string text)
    {
        _deferred = deferred;
        _offset = deferred?.Length ?? 0;
        _buffer.Append(text);
    }

    public void Append(string? text)
    {
        CheckLength(text?.Length ?? 0);
        _buffer.Append(text);
    }

    public void Append(double number)
    {
        TypeConverter.AppendNumber(ref _buffer, number);
        CheckLength(0);
    }

    public void Append(JsString value)
    {
        // The field rather than ToString(): a short flat string, the usual part, costs one load.
        var text = value._value;
        if (text is null || text.Length >= JsString.MinDeferredConcatenationLength)
        {
            if (value.Length >= JsString.MinDeferredConcatenationLength)
            {
                CheckLength(value.Length);
                Join(value);
                return;
            }

            text = value.ToString();
        }

        Append(text);
    }

    public JsString ToJsString()
    {
        if (_deferred is null)
        {
            return JsString.Create(_buffer.ToString());
        }

        Join(right: null);
        return _deferred;
    }

    public void Dispose() => _buffer.Dispose();

    /// <summary>Joins <see cref="Text"/>, then <paramref name="right"/> when there is one, to <see cref="Deferred"/>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Join(JsString? right)
    {
        var text = Text;
        if (text.Length > 0)
        {
            var head = JsString.Create(text.ToString());
            _deferred = _deferred is null ? head : JsString.Concat(_deferred, head, _context);
        }

        if (right is not null)
        {
            _deferred = _deferred is null ? right : JsString.Concat(_deferred, right, _context);
        }

        _pending = _buffer.Length;
        _offset = _deferred!.Length - (long) _pending;
    }

    /// <summary>
    /// Refuses a result longer than <see cref="JsString.MaxLength"/> before <paramref name="added"/> characters are added.
    /// The realm is resolved only inside the cold branch.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly void CheckLength(int added)
    {
        if (_precedingLength + _offset + _buffer.Length + added > JsString.MaxLength)
        {
            Throw.RangeError(_context.Engine.Realm, "Invalid string length");
        }
    }
}

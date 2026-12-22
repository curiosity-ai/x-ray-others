using C = XRay.Cgm.Internal.ElementCode;

namespace XRay.Cgm.Internal;

internal sealed partial class Interpreter
{
    private PendingText? _pendingText;

    /// <summary>A text whose last piece has not come yet: TEXT with "not final" goes on with APPEND TEXT, with other attributes if it likes.</summary>
    private sealed record PendingText(Pt Position, Pt? Box, GraphicsState State, ClipState? Clip, List<DisplayItem>? Sink, CgmStructure? Structure)
    {
        public List<TextRun> Runs { get; } = [];
    }

    // Attributes, controls and the structures that mark a word of a text may stand between its pieces; everything else ends it.
    private static bool EndsText(int code) =>
        code >> 8 is 0 or 2 or 4 or 8
        && code is not (C.NoOp or C.AppendText or C.BeginApplicationStructure or C.BeginApplicationStructureBody or C.EndApplicationStructure);

    private void TextElement(int code, ParameterReader p)
    {
        if (code != C.AppendText)
        {
            Pt? box = code == C.RestrictedText ? p.Point() : null;
            _pendingText = new PendingText(p.Point(), box, _state.Clone(), Clip, _sinks.TryPeek(out var sink) ? sink : null, _structures.TryPeek(out var structure) ? structure.Structure : null);
        }
        else if (_pendingText is null)
        {
            throw new ParameterException("APPEND TEXT does not follow a text.");
        }

        var final = p.Enum(EnumWords.Final) == 1;
        if (_pendingText.Runs.Count < 10_000)
        {
            _pendingText.Runs.Add(Run(p.String()));
        }

        if (final)
        {
            FlushText();
        }
    }

    private TextRun Run(byte[] bytes)
    {
        var bundle = _tables.TextBundles.GetValueOrDefault(_state.TextBundle);
        var index = Choose(Asf.TextFont, _state.Font, bundle?.Font);
        var font = index >= 1 && index <= _metafile.Fonts.Count ? _metafile.Fonts[index - 1] : _metafile.Fonts.Count > 0 ? _metafile.Fonts[0] : FontInfo.Default;
        var set = _state.CharacterSet;
        var encoding = set >= 1 && set <= _metafile.CharacterSets.Count ? _metafile.CharacterSets[set - 1] : FixedEncoding;
        var text = font.Encoding switch
        {
            FontEncoding.Symbol => CharacterSets.FromSymbol(bytes),
            FontEncoding.Dingbats => CharacterSets.FromDingbats(bytes),
            _ => CharacterSets.Decode(bytes, encoding),
        };
        return new TextRun(
            text,
            font,
            Math.Abs(_state.CharacterHeight ?? DefaultLongestSide / 100),
            Math.Abs(Choose(Asf.Expansion, _state.Expansion, bundle?.Expansion)),
            Choose(Asf.Spacing, _state.Spacing, bundle?.Spacing),
            Resolve(Choose(Asf.TextColour, _state.TextColour, bundle?.Colour), Rgba.Black),
            _state.Score);
    }

    private void FlushText()
    {
        if (_pendingText is not { } text)
        {
            return;
        }

        _pendingText = null;
        text.Runs.RemoveAll(r => r.Text.Length == 0);
        var s = text.State;
        if (text.Runs.Count == 0 || s.Up == default || s.Base == default || !(text.Runs.Max(r => r.Height) > 0))
        {
            return;
        }

        var item = new TextItem
        {
            Position = text.Position,
            Runs = text.Runs,
            Up = s.Up.Unit(),
            Base = s.Base.Unit(),
            Direction = s.TextPath,
            Horizontal = s.Horizontal,
            Vertical = s.Vertical,
            ContinuousHorizontal = s.ContinuousHorizontal,
            ContinuousVertical = s.ContinuousVertical,
            Box = text.Box,
            RestrictionType = s.RestrictionType,
            Along = s.TextPathMode != 0 ? _textPath : null,
            TurnWithPath = s.TextPathMode == 2,
            Clip = text.Clip,
            Opacity = s.Opacity,
        };
        Emit(item, text.Sink);

        // Text of a segment is reported where the segment is defined, once, however often it is copied.
        if (_picture is not null && item.Value.Trim().Length > 0)
        {
            var layout = TextLayout.Measure(item);
            var font = text.Runs[0].Font;
            _picture.Add(new CgmText(
                item.Value,
                item.Position + (item.Base * layout.Left),
                text.Runs.Max(r => r.Height),
                Math.Atan2(item.Base.Y, item.Base.X) * 180 / Math.PI,
                item.Direction == 0 ? layout.Width : 0,
                ReferenceEquals(font, FontInfo.Default) ? null : font.Name,
                text.Structure));
        }
    }
}

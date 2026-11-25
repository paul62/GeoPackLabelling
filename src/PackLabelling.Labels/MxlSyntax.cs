using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace PackLabelling.Labels;

// MXL 8 uses a binary version header followed by a brace/comma UTF-8 tree.
// Quotes inside quoted strings are doubled. Line breaks are not record separators.
internal sealed record MxlNode(string? Atom, bool Quoted, List<MxlNode>? Items) {
    public IReadOnlyList<MxlNode> List => Items ?? throw new InvalidDataException("Ожидалась группа MXL.");
    public string Text => Atom ?? throw new InvalidDataException("Ожидалось значение MXL.");
    public long Number => !Quoted && long.TryParse(Text,NumberStyles.Integer,CultureInfo.InvariantCulture,out long n)
        ? n : throw new InvalidDataException("Ожидалось целое число MXL.");
    public int Int => checked((int)Number);
}

internal sealed class MxlSyntax(string source) {
    private int _position, _nodes;
    public const int MaximumBytes=5*1024*1024;

    public static MxlNode Read(byte[] bytes) {
        if(bytes.Length is < 17 or > MaximumBytes || !bytes.AsSpan(0,7).SequenceEqual("MOXCEL\0"u8))
            throw new InvalidDataException("Ожидался MXL 1С размером до 5 МБ.");
        ushort major=BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(7,2));
        ushort minor=BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(9,2));
        ushort version=BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(11,2));
        if(major!=8 || minor!=1 || version is not (11 or 12) || !bytes.AsSpan(13,3).SequenceEqual(new byte[]{239,187,191}))
            throw new InvalidDataException("Поддерживается MXL 8.1.11 / 8.1.12 с UTF-8 BOM.");
        string source=new UTF8Encoding(false,true).GetString(bytes,16,bytes.Length-16);
        var reader=new MxlSyntax(source); var root=reader.Value(0); reader.WhiteSpace();
        if(reader._position!=source.Length || root.List.Count<16 || root.List[0].Int!=major || root.List[1].Int!=minor || root.List[2].Int!=version)
            throw new InvalidDataException("Неверная версия или окончание MXL.");
        return root;
    }

    private void WhiteSpace(){while(_position<source.Length && char.IsWhiteSpace(source[_position]))_position++;}
    private MxlNode Value(int depth) {
        if(depth>64 || ++_nodes>200000)throw new InvalidDataException("Превышена сложность MXL.");
        WhiteSpace(); if(_position>=source.Length)throw new InvalidDataException("Оборванный MXL.");
        if(source[_position]=='{') {
            _position++;var items=new List<MxlNode>();WhiteSpace();
            if(_position<source.Length && source[_position]=='}'){_position++;return new(null,false,items);}
            while(true) {
                items.Add(Value(depth+1)); WhiteSpace();
                if(_position>=source.Length)throw new InvalidDataException("Незакрытая группа MXL.");
                char delimiter=source[_position++];
                if(delimiter=='}')return new(null,false,items);
                if(delimiter!=',')throw new InvalidDataException("Ожидалась запятая MXL.");
            }
        }
        if(source[_position]=='"') {
            _position++;var value=new StringBuilder();
            while(_position<source.Length) {
                char c=source[_position++];
                if(c=='"') {
                    if(_position<source.Length && source[_position]=='"'){_position++;value.Append('"');}
                    else return new(value.ToString(),true,null);
                } else value.Append(c);
            }
            throw new InvalidDataException("Незакрытая строка MXL.");
        }
        int start=_position;
        while(_position<source.Length && source[_position] is not (',' or '}'))_position++;
        string atom=source[start.._position].Trim();
        if(atom.Length==0)throw new InvalidDataException("Пустое значение MXL.");
        return new(atom,false,null);
    }
}

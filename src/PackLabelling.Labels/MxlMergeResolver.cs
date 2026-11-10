namespace PackLabelling.Labels;

internal static class MxlMergeResolver {
    internal static IReadOnlyList<MxlRange> Resolve(int columns,int rows,List<MxlRange> explicitRanges,
        List<(MxlRange Range,int Axis)> unmerges,MxlNode rowBlock,MxlNode columnBlock) {
        void Validate(MxlRange r) {
            if(r.Left<0||r.Top<0||r.Right>=columns||r.Bottom>=rows||r.Right<r.Left||r.Bottom<r.Top)
                throw new InvalidDataException("Область выходит за пределы MXL.");
        }
        var occupied=new MxlRange?[checked(columns*rows)];
        void Add(MxlRange range) {
            Validate(range);
            for(int row=range.Top;row<=range.Bottom;row++)for(int col=range.Left;col<=range.Right;col++) {
                int index=row*columns+col;
                if(occupied[index] is {} existing&&existing!=range)
                    throw new InvalidDataException("Противоречивые объединения ячеек MXL.");
                occupied[index]=range;
            }
        }
        foreach(var r in explicitRanges)Add(r);
        var exceptions=new byte[occupied.Length];
        foreach(var (r,axis) in unmerges) {
            Validate(r);
            for(int row=r.Top;row<=r.Bottom;row++)for(int col=r.Left;col<=r.Right;col++)
                exceptions[row*columns+col]|=(byte)axis;
        }
        (int Start,int End)?[] Spans(MxlNode block,bool vertical) {
            int limit=vertical?rows:columns;var spans=new (int,int)?[limit];var list=block.List;
            int count=list[0].Int;
            if(count<0||count>limit||list.Count!=count+1)throw new InvalidDataException("Повреждены объединения строк или колонок MXL.");
            foreach(var node in list.Skip(1)) {
                var a=node.List;
                if(a.Count!=(vertical?5:6)||a[4].Int!=0||
                    (vertical?(a[0].Int!=-1||a[2].Int!=-1):(a[1].Int!=-1||a[3].Int!=-1)))
                    throw new InvalidDataException("Неизвестное объединение строк или колонок MXL.");
                int start=a[vertical?1:0].Int,end=a[vertical?3:2].Int;
                if(start<0||end<start||end>=limit)throw new InvalidDataException("Объединение строк или колонок выходит за пределы MXL.");
                for(int i=start;i<=end;i++) {
                    if(spans[i] is {} old&&old!=(start,end))throw new InvalidDataException("Пересекающиеся объединения строк или колонок MXL.");
                    spans[i]=(start,end);
                }
            }
            return spans;
        }
        var vertical=Spans(rowBlock,true);var horizontal=Spans(columnBlock,false);
        var generated=new HashSet<MxlRange>();
        for(int row=0;row<rows;row++)for(int col=0;col<columns;col++) {
            int i=row*columns+col;if(occupied[i] is not null)continue;
            var v=(exceptions[i]&1)==0?vertical[row]:null;
            var h=(exceptions[i]&2)==0?horizontal[col]:null;
            var range=new MxlRange(h?.Start??col,v?.Start??row,h?.End??col,v?.End??row);
            if(range.Left!=range.Right||range.Top!=range.Bottom)generated.Add(range);
        }
        var result=new List<MxlRange>(explicitRanges);
        foreach(var range in generated.OrderBy(r=>r.Top).ThenBy(r=>r.Left)) {
            // Each point must resolve to the same rectangle. This catches partial
            // exclusions and overlaps instead of silently printing a guessed frame.
            for(int row=range.Top;row<=range.Bottom;row++)for(int col=range.Left;col<=range.Right;col++) {
                int i=row*columns+col;
                var v=(exceptions[i]&1)==0?vertical[row]:null;
                var h=(exceptions[i]&2)==0?horizontal[col]:null;
                if(range!=new MxlRange(h?.Start??col,v?.Start??row,h?.End??col,v?.End??row))
                    throw new InvalidDataException("Противоречивые исключения объединений MXL.");
            }
            Add(range);result.Add(range);
        }
        return result;
    }
}

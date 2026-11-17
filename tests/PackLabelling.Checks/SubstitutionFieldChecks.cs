using PackLabelling.Labels;

internal static class SubstitutionFieldChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static void Reject(Action run){try{run();}catch(InvalidDataException){return;}throw new Exception("Invalid custom substitution was accepted.");}
    public static Task ConstantsDependenciesAndMissingFields() {
        var definitions=new Dictionary<string,string>{{"Description","{ProductCategory} — {ProductMark}, линия 12"},{"FullDescription","{Description} ({BatchNumber})"},{"Literal","{{const}}"}};
        var fields=new Dictionary<string,string>{{"ProductCategory","МАТЕРИАЛ"},{"ProductMark","А"},{"BatchNumber","42"}};
        var result=SubstitutionFields.Evaluate(definitions,fields);
        Check(result.Fields["FullDescription"]=="МАТЕРИАЛ — А, линия 12 (42)"&&result.Fields["Literal"]=="{const}","Field combination, dependency or literal braces changed.");
        Check(!fields.ContainsKey("Description"),"Evaluating substitutions mutated ERP fields.");
        fields.Remove("ProductMark");var preview=SubstitutionFields.Evaluate(definitions,fields,true);
        Check(preview.Missing.SequenceEqual(new[]{"ProductMark"})&&preview.Fields["Description"].Contains("[?]",StringComparison.Ordinal),"Missing ERP input was hidden in preview.");
        Reject(()=>SubstitutionFields.Evaluate(definitions,fields));
        Reject(()=>SubstitutionFields.Validate(new Dictionary<string,string>{{"A","{B}"},{"B","{A}"}}));
        Reject(()=>SubstitutionFields.Validate(new Dictionary<string,string>{{"ProductCode","overridden"}}));
        Reject(()=>SubstitutionFields.Validate(new Dictionary<string,string>{{"MyField","{Missing"}}));
        Reject(()=>SubstitutionFields.Validate(new Dictionary<string,string>{{"MyField","{QRVariablePart}"}}));
        var used=SubstitutionFields.UsedBy(definitions,new[]{"FullDescription"});
        Check(used.Count==2&&used.ContainsKey("Description")&&!used.ContainsKey("Literal"),"Shared profiles retained unrelated computed fields or lost a dependency.");
        return Task.CompletedTask;
    }
}

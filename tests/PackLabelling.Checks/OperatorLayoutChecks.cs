using PackLabelling.Contracts;
using PackLabelling.Infrastructure;
internal static class OperatorLayoutChecks {
    public static Task PersistenceAndIdentity() {
        string root=Path.Combine(Path.GetTempPath(),"OperatorLayout-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try {
            string path=Path.Combine(root,"Interface.json");var store=new OperatorLayoutStore(path);
            if(!store.Read().SequenceEqual(OperatorLayoutStore.DefaultOrder))throw new Exception("Missing interface settings lost the default order.");
            MarkerId[] reversed=[MarkerId.PalletSide2,MarkerId.PalletSide1,MarkerId.Roll];store.Save(reversed);
            if(!new OperatorLayoutStore(path).Read().SequenceEqual(reversed))throw new Exception("Applicator order did not survive reopening the workstation settings.");
            foreach(var invalid in new[]{new[]{MarkerId.Roll,MarkerId.Roll,MarkerId.PalletSide2},new[]{MarkerId.Roll},new[]{MarkerId.Roll,MarkerId.PalletSide1,(MarkerId)42}}) {
                bool rejected=false;try{store.Save(invalid);}catch(InvalidDataException){rejected=true;}
                if(!rejected||!store.Read().SequenceEqual(reversed))throw new Exception("Invalid order changed an applicator identity or destroyed valid settings.");
            }
            File.WriteAllText(path,"broken");if(!store.Read().SequenceEqual(OperatorLayoutStore.DefaultOrder))throw new Exception("Damaged interface settings prevented safe default ordering.");
        }finally{Directory.Delete(root,true);}return Task.CompletedTask;
    }
}

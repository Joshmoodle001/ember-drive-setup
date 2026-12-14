using System; using System.Globalization; namespace DriveSetup {
    static class Flow {
        internal const int Image=0, Target=1, Review=2, Work=3;
        internal static bool CanProceed(int page, bool busy, bool image, bool target, bool edition, bool planned) {
            return !busy && (page==Image ? image : page==Target ? image && target && edition : page==Review && planned);
        }
        internal static string ErasePhrase(int disk) { return "ERASE DISK "+disk.ToString(CultureInfo.InvariantCulture); }
        internal static bool CorrectErase(string text,int disk) { return String.Equals(text,ErasePhrase(disk),StringComparison.Ordinal); }
    }



static class Tests {
    static void Check(bool ok,string label){if(!ok)throw new Exception(label);}
    static void Main(){
        int tests=0;
        for(int page=-1;page<=4;page++)for(int i=0;i<32;i++){
            bool busy=(i&1)!=0, iso=(i&2)!=0, disk=(i&4)!=0, ed=(i&8)!=0, plan=(i&16)!=0;
            bool expected=false;
            if(!busy){
                if(page==0) expected=iso;
                if(page==1) expected=iso&&disk&&ed;
                if(page==2) expected=plan;
            }
            Check(Flow.CanProceed(page,busy,iso,disk,ed,plan)==expected,"Unexpected next-button state");tests++;
        }
        foreach(string invalid in new[]{null,"","erase disk 4","ERASE DISK 04","ERASE DISK 5","ERASE DISK 4 "," ERASE DISK 4","ERASE DISK 4\r\n"}){
            Check(!Flow.CorrectErase(invalid,4),"Unexpected erase confirmation");tests++;
        }
        Check(Flow.CorrectErase("ERASE DISK 4",4),"Correct confirmation refused");tests++;
        CultureInfo.CurrentCulture=new CultureInfo("ar-SA");
        Check(Flow.ErasePhrase(12)=="ERASE DISK 12","Confirmation should not depend on display locale");tests++;
        Console.WriteLine(tests+" wizard and erase-confirmation checks passed.");
    }
}

}
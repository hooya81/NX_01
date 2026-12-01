// UTL_Save.cs — 저장 (NX 기본 Save 대신 쓰는 저장 기능)
// NX 기본 Save 버튼은 UTL_Save.men 에서 숨기고, 이 기능을 'Save' 버튼(SEMES_FILE_SAVE, Ctrl+S)으로 붙인다.
//
// 하는 일
//   1. 저장할 파트(작업 파트, 없으면 표시 파트)에 필수 속성이 모두 있는지 검사한다.
//      필수 속성 목록 = UTL_Save.txt (DLL 과 같은 폴더, 없으면 C:\NXApp\SEMES\05_NXUtility\application)
//      한 줄에 하나:  속성이름            또는  속성이름=화면에 보일 이름
//      빈 줄과 # 로 시작하는 줄은 무시. 파일이 없으면 검사하지 않고 그 사실을 알린다.
//   2. 빠진 속성이 하나라도 있으면 목록을 보여 주고 저장하지 않는다.
//   3. 모두 있으면 NX 기본 Save 와 같이 저장한다 (바뀐 컴포넌트도 같이 저장).
//      저장하지 못한 파트가 있으면 파트 이름과 이유를 보여 준다.
//
// 검사 대상은 저장하는 파트 하나다. 같이 저장되는 컴포넌트의 속성은 검사하지 않는다.
// Save All, 닫기 → 저장, NX 종료 때 묻는 저장은 이 기능을 거치지 않는다.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Collections.Generic;
using NXOpen;
using NXOpen.UF;

public class UTL_Save
{
    static Session s;
    static UFSession ufs;
    static UI theUI;
    const string Title = "저장";

    public static void Main(string[] args)
    {
        s = Session.GetSession(); ufs = UFSession.GetUFSession(); theUI = UI.GetUI();
        try
        {
            Part part = (s.Parts.Work ?? s.Parts.Display) as Part;
            if (part == null) { Show(NXMessageBox.DialogType.Warning, "열린 파트가 없습니다."); return; }

            // 1. 필수 속성 검사
            string cfg;
            List<KeyValuePair<string, string>> req = ReadRequired(out cfg);
            if (req == null)
                Log("필수 속성 목록 파일(UTL_Save.txt)이 없어 검사 없이 저장합니다.");
            else
            {
                List<string> missing = Missing(part, req);
                if (missing.Count > 0)
                {
                    Show(NXMessageBox.DialogType.Error,
                         "필수 속성이 비어 있어 저장하지 않았습니다.\n\n파트: " + part.Leaf + "\n빠진 속성:\n  - "
                         + string.Join("\n  - ", missing) + "\n\n속성을 채운 뒤 다시 저장하세요.");
                    return;
                }
            }

            // 2. 저장 (NX 기본 Save 와 같이 바뀐 컴포넌트도 같이)
            PartSaveStatus st = part.Save(BasePart.SaveComponents.True, BasePart.CloseAfterSave.False);
            try
            {
                int n = st.NumberUnsavedParts;
                if (n > 0)
                {
                    var t = new StringBuilder("저장하지 못한 파트가 있습니다.\n");
                    for (int i = 0; i < n; i++)
                    {
                        string nm = "?", why = "?";
                        try { BasePart bp = st.GetPart(i); nm = bp != null ? bp.Leaf : "?"; } catch { }
                        try { why = ErrText(st.GetStatus(i)); } catch { }
                        t.Append("\n  - " + nm + " : " + why);
                    }
                    Show(NXMessageBox.DialogType.Warning, t.ToString());
                }
                else
                {
                    try { ufs.Ui.SetStatus("저장했습니다: " + part.Leaf); } catch { }
                }
            }
            finally { st.Dispose(); }
        }
        catch (NXException ex) { Show(NXMessageBox.DialogType.Error, "저장 실패: " + ex.Message); }
        catch (Exception ex) { Show(NXMessageBox.DialogType.Error, "저장 실패: " + ex.Message + "\n" + ex.StackTrace); }
    }
    public static int GetUnloadOption(string dummy) { return (int)Session.LibraryUnloadOption.Immediately; }

    // 필수 속성 목록 읽기. 파일이 없으면 null.  (이름, 화면 표시 이름)
    static List<KeyValuePair<string, string>> ReadRequired(out string path)
    {
        path = null;
        var dirs = new List<string>();
        try { dirs.Add(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)); } catch { }
        dirs.Add(@"C:\NXApp\SEMES\05_NXUtility\application");
        foreach (string d in dirs)
        {
            if (string.IsNullOrEmpty(d)) continue;
            string f = Path.Combine(d, "UTL_Save.txt");
            if (File.Exists(f)) { path = f; break; }
        }
        if (path == null) return null;
        var list = new List<KeyValuePair<string, string>>();
        foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            int eq = line.IndexOf('=');
            string name = (eq >= 0 ? line.Substring(0, eq) : line).Trim();
            string show = (eq >= 0 ? line.Substring(eq + 1) : "").Trim();
            if (name.Length == 0) continue;
            list.Add(new KeyValuePair<string, string>(name, show.Length > 0 ? show + " (" + name + ")" : name));
        }
        return list;
    }

    // 없거나 값이 비어 있는 속성의 표시 이름 목록
    static List<string> Missing(Part part, List<KeyValuePair<string, string>> req)
    {
        var miss = new List<string>();
        foreach (var kv in req)
        {
            string v = null;
            try
            {
                if (part.HasUserAttribute(kv.Key, NXObject.AttributeType.Any, -1))
                    v = part.GetUserAttributeAsString(kv.Key, NXObject.AttributeType.Any, -1);
            }
            catch { v = null; }
            if (string.IsNullOrWhiteSpace(v)) miss.Add(kv.Value);
        }
        return miss;
    }

    static string ErrText(int code)
    {
        try { string m; ufs.UF.GetFailMessage(code, out m); if (!string.IsNullOrEmpty(m)) return m; } catch { }
        return "오류 코드 " + code;
    }
    static void Show(NXMessageBox.DialogType t, string m) { try { theUI.NXMessageBox.Show(Title, t, m); } catch { } }
    static void Log(string m) { try { s.LogFile.WriteLine("UTL_Save: " + m); } catch { } }
}

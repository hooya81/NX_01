// UTL_DimArrange.cs — 치수 간격 정리 (Solid Edge 의 Arrange Dimensions 를 NX 도면에서)
// NX 편의기능 5번 '치수 간 간격 일괄 조정'.
// 대화상자: UTL_DimArrange.dlx (DLL 과 같은 폴더, 없으면 C:\NXApp\SEMES\05_NXUtility\application) — dlx_만들기.ps1 로 만듦
//
// 실행: 도면 시트를 연 상태에서 리본 SEMES → 05_NX편의기능 → Arrange Dimensions (또는 Ctrl+U → UTL_DimArrange.dll)
//   ⓪ 정렬 방식
//      자동정렬 = 정리할 뷰(뷰 테두리)나 치수를 고른다. 뷰를 고르면 그 뷰에 붙은 선형 치수 전부. (기존 동작 그대로)
//      수동정렬 = 치수만 고를 수 있다. 고른 치수만 정리하고, 고르지 않은 치수는 건드리지 않는다.
//                 '가장 안쪽 치수 위치 유지' 를 켜면 첫 줄 거리 대신, 고른 치수 중 형상에 가장 가까운 치수 자리가 첫 줄이 된다.
//   ① 정리할 대상을 고른다. 여러 개 가능.
//   ② 첫 줄 거리 · 줄 간격 (시트 mm). 고르거나 값을 바꾸면 몇 개가 몇 줄로 정리될지 계산만 해서 보여 준다.
//      치수는 OK / Apply 를 눌렀을 때 옮긴다.
//   OK = 옮기고 닫기 / Apply = 옮기고 다음 대상 / Cancel = 옮기지 않고 닫기. 확정 한 번 = Undo 하나 ("치수 간격 정리").
//   OK / Apply 때 정리한 수평·수직 치수 중 세트로 묶을 수 있는 것은 DimensionSet 으로 다시 만든다.
//      - Chain   : 같은 줄에서 끝이 이어지는 치수 2개 이상
//      - Baseline: 한쪽 끝(기준점)이 같고, 짧은 것부터 바로 바깥 줄로 이어 쌓인 치수 2개 이상 (세트 간격 = 줄 간격)
//      - 같은 뷰·같은 종류(수평/수직)·같은 쪽끼리만 묶는다. 이미 세트에 든 치수, 평행·수직거리·원통형 치수는 그대로.
//      - NX 에 기존 치수를 세트에 넣는 함수가 없어, 원래 치수와 같은 연관(재는 대상)으로 세트를 새로 만들고
//        스타일·덧붙인 글자를 옮긴 뒤 원래 치수를 지운다. 세트 만들기에 실패하면 원래 치수를 그대로 둔다.
//
// 정리 규칙
//   - 대상은 선형 치수 (수평·수직·평행·수직거리·원통형). 각도·반지름·지름·좌표·모따기 치수는 손대지 않는다.
//   - 치수가 있던 쪽(형상의 위·아래·왼쪽·오른쪽)은 바꾸지 않는다. 형상 범위 안에 있는 치수는 옮기지 않는다.
//   - 같은 쪽에서 구간이 겹치면 짧은 치수가 안쪽 (보조선이 다른 치수선을 가로지르지 않게).
//   - 끝이 이어지는 직렬 치수(같은 줄에 있던 것)는 같은 줄. 글자끼리 겹치면 다른 줄.
//   - n 번째 줄 = 형상 끝 + 첫 줄 거리 + (n-1) x 줄 간격. 치수선 위치만 옮기고 값·재는 대상·글자 좌우 위치는 그대로.
//   - 직렬로 쓸지 병렬로 쓸지(공차 누적)는 설계자가 정한 대로 두고 바꾸지 않는다.
//
// 읽는 법 (NX 2512): 치수의 화살표·치수선·보조선·글자 위치 = p.Annotations.CreateComponentData(치수) (시트 좌표).
//   형상 범위 = 뷰에 보이는 곡선(AskVisibleObjects, 표시 파트일 때)의 표본점을 시트로 옮겨 잼, 뷰 경계로 자름.
//   (UF_DRF_ask_ann_data 는 첫 보조선 하나만 주고 다음에서 "Incorrect object" — 2026-11-25 확인, 안 씀)
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Globalization;
using System.Collections.Generic;
using NXOpen;
using NXOpen.UF;
using NXOpen.Drawings;
using NXOpen.Annotations;
using NXOpen.BlockStyler;
using SelectObject = NXOpen.BlockStyler.SelectObject;
using Enumeration = NXOpen.BlockStyler.Enumeration;
using Toggle = NXOpen.BlockStyler.Toggle;

public class UTL_DimArrange
{
    static Session s;
    static UFSession ufs;
    static UI theUI;
    static Part p;
    static Part prevWork;

    BlockDialog dlg;
    SelectObject selTarget;
    Enumeration enumMode;          // 0 = 자동정렬, 1 = 수동정렬 (dlx 에 없으면 자동정렬로만 동작)
    Toggle togKeepFirst;           // 수동정렬: 가장 안쪽 치수 위치 유지
    DoubleBlock dblFirst, dblPitch;
    UIBlock lblResult;
    Session.UndoMarkId mark;
    bool hasMark;
    readonly Dictionary<Tag, Point3d> moved = new Dictionary<Tag, Point3d>();   // 미리 옮긴 치수의 원래 원점
    readonly Dictionary<Tag, double> offsets = new Dictionary<Tag, double>();   // 간격값을 바꾼 Baseline 세트의 원래 간격값
    readonly Arranger arr = new Arranger();
    Arranger.Plan lastPlan;        // 마지막으로 옮긴 계획 (OK / Apply 때 치수 세트 만들기에 씀)
    public string LastSay = "";
    static readonly string[] ModeNames = { "자동정렬", "수동정렬" };
    bool curManual;                // 지금 선택 필터가 맞춰진 방식

    // ================= 진입점 =================
    public static void Main(string[] args)
    {
        Init();
        UTL_DimArrange me = null;
        try
        {
            if (!Begin()) return;
            me = new UTL_DimArrange(true);
            me.dlg.Launch();
        }
        catch (Exception ex) { theUI.NXMessageBox.Show("치수 간격 정리", NXMessageBox.DialogType.Error, ex.Message + "\n" + ex.StackTrace); }
        finally
        {
            if (me != null) me.Dispose();
            End();
        }
    }
    public static int GetUnloadOption(string dummy) { return (int)Session.LibraryUnloadOption.Immediately; }
    static void Init() { s = Session.GetSession(); ufs = UFSession.GetUFSession(); theUI = UI.GetUI(); }

    // 도면 = 표시 파트. 작업 파트가 컴포넌트로 바뀌어 있으면 잠깐 도면으로 맞추고 끝나면 되돌림.
    public static bool Begin()
    {
        Init();
        p = s.Parts.Display as Part;
        if (p == null || p.DrawingSheets.CurrentDrawingSheet == null)
        {
            theUI.NXMessageBox.Show("치수 간격 정리", NXMessageBox.DialogType.Warning, "도면 시트를 연 상태에서 실행하세요.");
            return false;
        }
        prevWork = s.Parts.Work;
        if (prevWork == null || prevWork.Tag != p.Tag) s.Parts.SetWork(p);
        return true;
    }
    public static void End()
    {
        try { if (prevWork != null && p != null && prevWork.Tag != p.Tag) s.Parts.SetWork(prevWork); } catch { }
    }

    public UTL_DimArrange(bool withDialog)
    {
        if (s == null) Init();
        if (!withDialog) return;
        dlg = theUI.CreateDialog(DlxPath());
        dlg.AddInitializeHandler(Initialize);
        dlg.AddDialogShownHandler(Shown);
        dlg.AddUpdateHandler(Update);
        dlg.AddApplyHandler(Apply);
        dlg.AddOkHandler(Ok);
        dlg.AddCancelHandler(Cancel);
        dlg.AddCloseHandler(Close);
    }
    static string DlxPath()
    {
        var dirs = new List<string>();
        try { dirs.Add(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)); } catch { }
        dirs.Add(@"C:\NXApp\SEMES\05_NXUtility\application");
        foreach (string d in dirs)
        {
            if (string.IsNullOrEmpty(d)) continue;
            string f = Path.Combine(d, "UTL_DimArrange.dlx");
            if (File.Exists(f)) return f;
        }
        return "UTL_DimArrange.dlx";   // NX 가 application 폴더에서 찾음
    }
    public void Dispose()
    {
        try { if (dlg != null) dlg.Dispose(); } catch { }
        dlg = null;
    }

    // ================= 대화상자 콜백 =================
    void Initialize()
    {
        selTarget = (SelectObject)dlg.TopBlock.FindBlock("selTarget");
        dblFirst = (DoubleBlock)dlg.TopBlock.FindBlock("dblFirst");
        dblPitch = (DoubleBlock)dlg.TopBlock.FindBlock("dblPitch");
        lblResult = dlg.TopBlock.FindBlock("lblResult");
        try { enumMode = dlg.TopBlock.FindBlock("enumMode") as Enumeration; } catch { enumMode = null; }
        try { togKeepFirst = dlg.TopBlock.FindBlock("togKeepFirst") as Toggle; } catch { togKeepFirst = null; }
        if (enumMode != null)
        {
            try
            {
                string[] cur = enumMode.GetEnumMembers();
                if (cur == null || cur.Length != ModeNames.Length || !cur.SequenceEqual(ModeNames)) enumMode.SetEnumMembers(ModeNames);
            }
            catch { }
            try { enumMode.RetainValue = true; } catch { }
        }
        try { if (togKeepFirst != null) togKeepFirst.RetainValue = true; } catch { }
        try { dblFirst.RetainValue = true; dblPitch.RetainValue = true; } catch { }   // 다음 실행 때 마지막 값
        curManual = IsManual();
        SetFilter(curManual);
        ShowModeBlocks();
    }
    // 정렬 방식 → 선택 필터. 자동 = 치수 + 뷰, 수동 = 치수만.
    void SetFilter(bool manual)
    {
        var m = new List<Selection.MaskTriple> { Mask(UFConstants.UF_dimension_type, UFConstants.UF_all_subtype, 0) };   // 치수 (정리 대상이 아닌 종류는 계산에서 뺌)
        if (!manual) m.Add(Mask(UFConstants.UF_view_type, UFConstants.UF_all_subtype, 0));                                 // 도면 뷰 → 그 뷰의 치수 전부
        selTarget.SetSelectionFilter(Selection.SelectionAction.ClearAndEnableSpecific, m.ToArray());
        try { selTarget.Label = manual ? "치수" : "뷰 또는 치수"; } catch { }
    }
    bool IsManual()
    {
        if (enumMode == null) return false;
        try { return enumMode.ValueAsString == ModeNames[1]; } catch { return false; }
    }
    bool KeepFirst()
    {
        if (togKeepFirst == null) return false;
        try { return togKeepFirst.Value; } catch { return false; }
    }
    void ShowModeBlocks()
    {
        bool man = IsManual();
        try { if (togKeepFirst != null) togKeepFirst.Show = man; } catch { }
        try { dblFirst.Enable = !(man && KeepFirst()); } catch { }
    }
    string PickCue() { return IsManual() ? "정렬할 치수를 고르세요 (수동정렬)" : "정리할 뷰나 치수를 고르세요"; }
    static Selection.MaskTriple Mask(int t, int st, int solid)
    {
        Selection.MaskTriple m = new Selection.MaskTriple(); m.Type = t; m.Subtype = st; m.SolidBodySubtype = solid; return m;
    }
    void Shown()
    {
        NewMark();
        Say(PickCue());
    }
    int Update(UIBlock block)
    {
        try
        {
            if (block != null && (block == enumMode || block == togKeepFirst))
            {
                bool man = IsManual();
                if (man != curManual)
                {
                    // 방식이 바뀌면 고른 것을 비움 (뷰가 골라진 채로 수동이 되지 않게)
                    curManual = man;
                    SetFilter(man);
                    try { selTarget.SetSelectedObjects(new TaggedObject[0]); selTarget.Focus(); } catch { }
                }
                ShowModeBlocks();
            }
            Check(Picked(), dblFirst.Value, dblPitch.Value);   // 계산만, 옮기지 않음
        }
        catch (Exception ex) { Say("오류: " + ex.Message); Log("오류 " + ex); }
        return 0;
    }
    int Apply()
    {
        string r = Run();
        NewMark();
        try { selTarget.SetSelectedObjects(new TaggedObject[0]); selTarget.Focus(); } catch { }
        Say(r + (IsManual() ? " — 다음 치수를 고르세요" : " — 다음 뷰나 치수를 고르세요"));
        return 0;
    }
    int Ok() { Run(); return 0; }
    // OK / Apply: 지금 고른 것과 값으로 실제로 옮기고 확정 (Undo 하나)
    string Run()
    {
        try
        {
            TaggedObject[] picked = Picked();
            if (picked.Length == 0) { Commit(); return "고른 것이 없어 옮기지 않았습니다"; }
            lastPlan = null;
            string sum = Preview(picked, dblFirst.Value, dblPitch.Value);
            int nSet = 0;
            string sets = "";
            if (lastPlan != null)
            {
                var sp = Arranger.PlanSets(p, lastPlan);
                sets = Arranger.MakeSets(p, sp, arr.Pitch, out nSet);
                // 세트로 다시 만든 치수는 지워졌으므로 되돌리기 목록에서 뺌
                foreach (var x in sp) foreach (var it in x.M) if (x.Done) moved.Remove(it.D.Tag);
            }
            Commit(nSet);
            return "적용: " + sum + sets;
        }
        catch (Exception ex)
        {
            // 지우고 새로 만든 것까지 되돌리려면 Undo 표시로 돌아가는 게 가장 확실
            bool undone = false;
            if (hasMark) { try { s.UndoToMark(mark, null); undone = true; } catch { } }
            if (!undone) Arranger.Restore(moved, offsets);
            moved.Clear(); offsets.Clear();
            DropMark();
            Say("오류: " + ex.Message); Log("오류 " + ex);
            return "오류로 되돌렸습니다: " + ex.Message;
        }
    }
    int Cancel() { Arranger.Restore(moved, offsets); DropMark(); return 0; }
    int Close() { Arranger.Restore(moved, offsets); DropMark(); return 0; }

    TaggedObject[] Picked()
    {
        TaggedObject[] a = selTarget == null ? null : selTarget.GetSelectedObjects();
        return a ?? new TaggedObject[0];
    }
    void Say(string t)
    {
        LastSay = t;
        try { if (lblResult != null) lblResult.Label = t; } catch { }
    }
    void NewMark() { mark = s.SetUndoMark(Session.MarkVisibility.Visible, "치수 간격 정리"); hasMark = true; }
    void DropMark()
    {
        if (!hasMark) return;
        try { s.DeleteUndoMark(mark, null); } catch { }
        hasMark = false;
    }
    static void Log(string m) { try { s.LogFile.WriteLine("UTL_DimArrange: " + m); } catch { } }

    // ================= 흐름 (대화상자 없이도 부를 수 있게 public) =================
    // 계산만 해서 결과를 보여 줌 (대화상자에서 고르거나 값을 바꿀 때). 치수는 옮기지 않는다.
    public string Check(TaggedObject[] picked, double first, double pitch)
    {
        if (picked == null || picked.Length == 0) { Say(dlg != null ? PickCue() : "정리할 뷰나 치수를 고르세요"); return LastSay; }
        if (first < 0 || pitch <= 0) { Say("첫 줄 거리는 0 이상, 줄 간격은 0 보다 크게 넣으세요"); return LastSay; }
        arr.First = first; arr.Pitch = pitch;
        arr.Manual = dlg != null && IsManual();
        arr.KeepFirst = arr.Manual && KeepFirst();
        Arranger.Plan pl = arr.Make(p, picked);
        int n = pl.Items.Count(i => i.Side != 0 && Math.Abs(i.Delta) >= 0.005);
        var sp = Arranger.PlanSets(p, pl);
        int nc = sp.Count(x => x.Chain), nb = sp.Count - nc;
        string st = sp.Count > 0 ? " · 세트로 묶을 것 Chain " + nc + ", Baseline " + nb : "";
        Say((arr.Manual ? "[수동] " : "") + pl.Summary() + st + (n > 0 || sp.Count > 0 ? " — OK/Apply 를 누르면 적용합니다" : " — 바꿀 것 없음"));
        return LastSay;
    }
    // 앞서 옮긴 것을 되돌리고, 지금 고른 것으로 다시 계산해 옮긴다. (OK / Apply 에서 부름)
    public string Preview(TaggedObject[] picked, double first, double pitch)
    {
        Arranger.Restore(moved, offsets);
        if (picked == null || picked.Length == 0) { Say(dlg != null ? PickCue() : "정리할 뷰나 치수를 고르세요"); return LastSay; }
        if (first < 0 || pitch <= 0) { Say("첫 줄 거리는 0 이상, 줄 간격은 0 보다 크게 넣으세요"); return LastSay; }
        arr.First = first; arr.Pitch = pitch;
        arr.Manual = dlg != null && IsManual();
        arr.KeepFirst = arr.Manual && KeepFirst();
        Arranger.Plan pl = arr.Make(p, picked);
        arr.Apply(pl, moved, offsets);
        lastPlan = pl;
        Say((arr.Manual ? "[수동] " : "") + pl.Summary());
        Log(pl.Summary());
        return LastSay;
    }
    public string Commit(int extra = 0)   // extra = 옮기기 말고 바뀐 것 (만든 치수 세트 수)
    {
        int n = moved.Count + extra;
        moved.Clear(); offsets.Clear();
        if (n == 0) DropMark();
        else
        {
            try { if (hasMark) s.SetUndoMarkName(mark, "치수 간격 정리 (" + n + "개)"); } catch { }
            hasMark = false;   // 표시는 Undo 용으로 남김
        }
        return n + "개 확정";
    }

    // 개발용: 표시 파트가 아니어도 계산만 보거나(apply=false), 옮기고 확인(apply=true, 되돌리기는 부른 쪽이)
    public static string DevRun(Part part, string[] viewNames, double first, double pitch, bool apply)
    {
        Init();
        var picked = new List<TaggedObject>();
        foreach (DraftingView v in part.DraftingViews)
            if (viewNames.Any(n => string.Equals(n, v.Name, StringComparison.OrdinalIgnoreCase))) picked.Add(v);
        Arranger a = new Arranger { First = first, Pitch = pitch };
        Arranger.Plan pl = a.Make(part, picked);
        StringBuilder r = new StringBuilder();
        r.AppendLine(pl.Dump());
        if (apply)
        {
            var mv = new Dictionary<Tag, Point3d>(); var of = new Dictionary<Tag, double>();
            a.Apply(pl, mv, of);
            r.AppendLine("옮긴 뒤: " + pl.Summary());
        }
        else r.AppendLine("(계산만) " + pl.Summary());
        return r.ToString();
    }

    // ================= 정리 계산 =================
    public class Arranger
    {
        public double First = 10.0, Pitch = 7.0;
        public bool Manual;      // 수동정렬: 고른 치수만 (뷰를 골라도 펼치지 않음)
        public bool KeepFirst;   // 수동정렬: 첫 줄 = 고른 치수 중 형상에 가장 가까운 치수 자리 (First 대신)
        const double Tol = 0.05;      // 같은 점으로 볼 거리 (시트 mm)
        const double Eps = 0.5;       // 치수선이 형상 끝에서 이만큼 안쪽이어도 바깥으로 봄
        const double TextGap = 0.5;   // 같은 줄 글자 사이 최소 틈
        const double Done = 0.05;     // 목표와 이만큼 안이면 제자리에 온 것
        readonly Dictionary<Tag, double[]> boxes = new Dictionary<Tag, double[]>();   // 뷰 → 형상 범위 (대화상자 동안 그대로)

        public class Item
        {
            public Dimension D; public DraftingView V; public string Name;
            public bool Horiz;                                // 치수선이 가로 → 위·아래로 쌓임
            public double A, B;                               // 치수선 방향 구간 (시트)
            public double TA = double.NaN, TB = double.NaN;   // 글자 구간 (같은 방향)
            public double Pos;                                // 치수선 위치 (가로면 y, 세로면 x)
            public int Side;                                  // +1 위/오른쪽, -1 아래/왼쪽, 0 형상 안
            public double Edge, Dist, Target, Delta;
            public int Level = -1;
            public int Sub;                                   // UF 치수 subtype (1 수평, 2 수직, ...)
            public bool Moved, Off;                           // 옮김 / 옮겼는데 목표에 안 옴
            public double Len { get { return B - A; } }
            public string SideName { get { return Side == 0 ? "형상 안" : Horiz ? (Side > 0 ? "위" : "아래") : (Side > 0 ? "오른쪽" : "왼쪽"); } }
        }
        public class Plan
        {
            public List<Item> Items = new List<Item>();
            public List<string> Skipped = new List<string>();
            public void Skip(string name, string why) { Skipped.Add(name + " (" + why + ")"); }
            public string Summary()
            {
                var outer = Items.Where(i => i.Side != 0).ToList();
                if (Items.Count == 0 && Skipped.Count == 0) return "고른 것에 치수가 없습니다";
                StringBuilder t = new StringBuilder();
                int mv = outer.Count(i => Math.Abs(i.Delta) >= 0.005);   // 옮길(옮긴) 치수
                t.Append("정리 " + outer.Count + "개 (옮김 " + mv + ")");
                var sides = outer.GroupBy(i => i.SideName).Select(g => g.Key + " " + (g.Max(i => i.Level) + 1) + "줄");
                if (outer.Count > 0) t.Append(" — " + string.Join(", ", sides));
                int inside = Items.Count(i => i.Side == 0);
                if (inside > 0) t.Append(" · 형상 안이라 그대로 " + inside);
                if (Skipped.Count > 0) t.Append(" · 뺌 " + Skipped.Count);
                var off = Items.Where(i => i.Off).Select(i => i.Name).ToList();
                if (off.Count > 0) t.Append(" · 제자리에 안 온 치수: " + string.Join(", ", off));
                return t.ToString();
            }
            public string Dump()
            {
                StringBuilder t = new StringBuilder();
                foreach (Item it in Items.OrderBy(i => i.V.Name).ThenBy(i => i.Horiz ? 0 : 1).ThenBy(i => -i.Side).ThenBy(i => i.Level).ThenBy(i => i.A))
                {
                    t.Append(it.V.Name + " " + it.Name + " [" + F(it.A) + "~" + F(it.B) + "] " + it.SideName);
                    if (it.Side != 0) t.Append(" " + (it.Level + 1) + "줄, 형상에서 " + F(it.Dist) + " → " + F(it.Side * (it.Target - it.Edge)) + " (옮김 " + F(it.Delta) + ")");
                    if (it.Off) t.Append(" ※ 옮긴 뒤 치수선 " + F(it.Pos));
                    t.AppendLine();
                }
                if (Skipped.Count > 0) t.AppendLine("뺌: " + string.Join(", ", Skipped));
                return t.ToString();
            }
        }

        public Plan Make(Part part, IEnumerable<TaggedObject> picked)
        {
            Plan pl = new Plan();
            foreach (Dimension d in Collect(part, picked, Manual))
            {
                string nm = NameOf(d);
                DraftingView v = ViewOf(d);
                if (v == null) { pl.Skip(nm, "뷰를 모름"); continue; }
                string why;
                Item it = Read(part, d, v, out why);
                if (it == null) { pl.Skip(nm, why); continue; }
                double[] bx = Box(part, v);
                if (bx == null) { pl.Skip(nm, "뷰 형상 범위를 모름"); continue; }
                Classify(it, bx);
                pl.Items.Add(it);
            }
            Levels(pl);
            return pl;
        }

        // 고른 것 → 치수 목록. 뷰는 그 뷰에 붙은 치수 전부, 치수 세트(Chain/Baseline)는 안의 치수 전부.
        // 수동정렬이면 뷰는 무시 (고른 치수만).
        static List<Dimension> Collect(Part part, IEnumerable<TaggedObject> picked, bool manual)
        {
            var dims = new List<Dimension>(); var seen = new HashSet<Tag>(); var views = new HashSet<Tag>();
            foreach (TaggedObject o in picked)
            {
                DraftingView v = o as DraftingView;
                if (v != null) { if (!manual) views.Add(v.Tag); continue; }
                DimensionSet ds = o as DimensionSet;
                if (ds != null) { foreach (Dimension d in ds.GetAllSubDimensions()) if (seen.Add(d.Tag)) dims.Add(d); continue; }
                Dimension dm = o as Dimension;
                if (dm != null && seen.Add(dm.Tag)) dims.Add(dm);
            }
            if (views.Count > 0)
                foreach (Dimension d in part.Dimensions)
                {
                    if (seen.Contains(d.Tag)) continue;
                    DraftingView dv = ViewOf(d);
                    if (dv != null && views.Contains(dv.Tag)) { seen.Add(d.Tag); dims.Add(d); }
                }
            return dims;
        }
        static DraftingView ViewOf(Dimension d)
        {
            try { Associativity a = d.GetFirstAssociativity(); if (a != null && a.ObjectView is DraftingView) return (DraftingView)a.ObjectView; } catch { }
            try { Associativity a = d.GetSecondAssociativity(); if (a != null && a.ObjectView is DraftingView) return (DraftingView)a.ObjectView; } catch { }
            return null;
        }
        static string NameOf(Dimension d)
        {
            if (!string.IsNullOrEmpty(d.Name)) return d.Name;
            try { return "치수 " + F(d.ComputedSize); } catch { return "치수 #" + d.Tag; }
        }

        // 치수 하나 읽기: 화살표 두 개(= 치수선 양 끝)로 방향·구간·위치, 글자 상자로 글자 구간
        static Item Read(Part part, Dimension d, DraftingView v, out string why)
        {
            why = null;
            int ty, st;
            ufs.Obj.AskTypeAndSubtype(d.Tag, out ty, out st);
            if (ty != UFConstants.UF_dimension_type || st < 1 || st > 5) { why = "선형 치수 아님"; return null; }
            ComponentData cd = null;
            try
            {
                cd = part.Annotations.CreateComponentData(d);
                Point3d a1, a2;
                ArrowComponent[] ar = cd.GetArrowComponents();
                if (ar.Length >= 2) { FarPair(ar.Select(x => x.Origin).ToList(), out a1, out a2); }
                else
                {
                    var dl = cd.GetLineComponents().Where(l => l.Type.ToString() == "Leader").Select(l => new[] { l.StartPoint, l.EndPoint }).SelectMany(x => x).ToList();
                    if (dl.Count < 2) { why = "치수선을 못 읽음"; return null; }
                    FarPair(dl, out a1, out a2);
                }
                Item it = new Item { D = d, V = v, Name = NameOf(d), Sub = st };
                if (Math.Abs(a1.Y - a2.Y) < 0.01 && Math.Abs(a1.X - a2.X) > 0.01) { it.Horiz = true; it.A = Math.Min(a1.X, a2.X); it.B = Math.Max(a1.X, a2.X); it.Pos = a1.Y; }
                else if (Math.Abs(a1.X - a2.X) < 0.01 && Math.Abs(a1.Y - a2.Y) > 0.01) { it.Horiz = false; it.A = Math.Min(a1.Y, a2.Y); it.B = Math.Max(a1.Y, a2.Y); it.Pos = a1.X; }
                else { why = "치수선이 기울어짐"; return null; }
                foreach (TextComponent t in cd.GetTextComponents())
                {
                    // 글자 원점 = 글자 밑줄 가운데 (2026-11-25 DimSet_test 에서 확인: AnnotationOrigin = 글자 위 가운데)
                    double an = t.GetAngle(), L = t.Length, H = t.Height; Point3d o = t.Origin;
                    double ux = Math.Cos(an), uy = Math.Sin(an), nx = -uy, ny = ux;
                    foreach (double[] c in new[] { new[] { -L / 2, 0.0 }, new[] { L / 2, 0.0 }, new[] { -L / 2, H }, new[] { L / 2, H } })
                    {
                        double w = it.Horiz ? o.X + c[0] * ux + c[1] * nx : o.Y + c[0] * uy + c[1] * ny;
                        if (double.IsNaN(it.TA) || w < it.TA) it.TA = w;
                        if (double.IsNaN(it.TB) || w > it.TB) it.TB = w;
                    }
                }
                return it;
            }
            catch (Exception ex) { why = "읽기 실패: " + ex.Message; return null; }
            finally { if (cd != null) cd.Dispose(); }
        }
        static void FarPair(List<Point3d> pts, out Point3d a, out Point3d b)
        {
            a = pts[0]; b = pts[1]; double best = -1;
            for (int i = 0; i < pts.Count; i++)
                for (int j = i + 1; j < pts.Count; j++)
                {
                    double dx = pts[i].X - pts[j].X, dy = pts[i].Y - pts[j].Y, dd = dx * dx + dy * dy;
                    if (dd > best) { best = dd; a = pts[i]; b = pts[j]; }
                }
        }

        // 뷰 형상 범위 (시트): 보이는 곡선 표본점. 표시 파트가 아니면(개발 시험) 바디 모서리로. 뷰 경계로 자름.
        double[] Box(Part part, DraftingView v)
        {
            double[] bx;
            if (boxes.TryGetValue(v.Tag, out bx)) return bx;
            var curves = new List<Tag>();
            try
            {
                int n1, n2; Tag[] o1, o2;
                ufs.View.AskVisibleObjects(v.Tag, out n1, out o1, out n2, out o2);
                if (o1 != null) curves.AddRange(o1);
                if (o2 != null) curves.AddRange(o2);
            }
            catch
            {
                foreach (Body b in part.Bodies) foreach (Edge e in b.GetEdges()) curves.Add(e.Tag);
            }
            double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
            foreach (Tag t in curves)
            {
                int ty, st;
                try { ufs.Obj.AskTypeAndSubtype(t, out ty, out st); } catch { continue; }
                int N = ty == UFConstants.UF_line_type ? 1 : (ty == UFConstants.UF_circle_type ? 64 : 32);
                for (int i = 0; i <= N; i++)
                {
                    double[] q = new double[3], tg = new double[3], pn = new double[3], bn = new double[3]; double tor, rad;
                    try { ufs.Modl.AskCurveProps(t, (double)i / N, q, tg, pn, bn, out tor, out rad); } catch { break; }
                    double[] d = new double[2];
                    ufs.View.MapModelToDrawing(v.Tag, q, d);
                    x0 = Math.Min(x0, d[0]); x1 = Math.Max(x1, d[0]); y0 = Math.Min(y0, d[1]); y1 = Math.Max(y1, d[1]);
                }
            }
            bx = x1 >= x0 ? new[] { x0, x1, y0, y1 } : null;
            if (bx != null)
            {
                try
                {
                    double[] vb = new double[4];
                    ufs.Draw.AskViewBorders(v.Tag, vb);   // xmin, ymin, xmax, ymax
                    if (vb[2] > vb[0] && vb[3] > vb[1])
                    {
                        double cx0 = Math.Max(bx[0], vb[0]), cx1 = Math.Min(bx[1], vb[2]), cy0 = Math.Max(bx[2], vb[1]), cy1 = Math.Min(bx[3], vb[3]);
                        if (cx1 > cx0 && cy1 > cy0) bx = new[] { cx0, cx1, cy0, cy1 };
                    }
                }
                catch { }
            }
            boxes[v.Tag] = bx;
            return bx;
        }

        static void Classify(Item it, double[] bx)
        {
            double lo = it.Horiz ? bx[2] : bx[0], hi = it.Horiz ? bx[3] : bx[1];
            if (it.Pos >= hi - Eps) { it.Side = 1; it.Edge = hi; }
            else if (it.Pos <= lo + Eps) { it.Side = -1; it.Edge = lo; }
            else it.Side = 0;
            it.Dist = it.Side * (it.Pos - it.Edge);
        }

        static double Ov(Item a, Item b) { return Math.Min(a.B, b.B) - Math.Max(a.A, b.A); }
        static bool TextHit(Item a, Item b) { return !double.IsNaN(a.TA) && !double.IsNaN(b.TA) && Math.Min(a.TB, b.TB) - Math.Max(a.TA, b.TA) > -TextGap; }
        static bool Conflict(Item a, Item b) { return Ov(a, b) > Tol || TextHit(a, b); }
        static bool Adjacent(Item a, Item b) { return Math.Abs(a.B - b.A) < Tol || Math.Abs(b.B - a.A) < Tol; }

        // 같은 뷰·같은 쪽끼리 줄 정하기: 짧은 것부터 놓고, 이미 놓인 것과 겹치면 그 바깥 줄.
        // 같은 줄에 있던 직렬 치수(끝이 이어짐)는 묶어서 같은 줄.
        void Levels(Plan pl)
        {
            foreach (var grp in pl.Items.Where(i => i.Side != 0).GroupBy(i => i.V.Tag.ToString() + (i.Horiz ? "H" : "V") + i.Side))
            {
                List<Item> L = grp.OrderBy(i => i.Len).ThenBy(i => i.Dist).ToList();
                int[] par = Enumerable.Range(0, L.Count).ToArray();
                Func<int, int> find = null;
                find = k => par[k] == k ? k : (par[k] = find(par[k]));
                for (int i = 0; i < L.Count; i++)
                    for (int j = i + 1; j < L.Count; j++)
                        if (Adjacent(L[i], L[j]) && Ov(L[i], L[j]) <= Tol && !TextHit(L[i], L[j]) && Math.Abs(L[i].Pos - L[j].Pos) < 0.5 * Pitch)
                            par[find(i)] = find(j);
                var units = Enumerable.Range(0, L.Count).GroupBy(k => find(k)).Select(g => g.Select(k => L[k]).ToList())
                            .OrderBy(u => u.Max(m => m.Len)).ThenBy(u => u.Min(m => m.Dist)).ToList();
                var placed = new List<Item>();
                foreach (List<Item> u in units)
                {
                    int lvl = 0;
                    foreach (Item m in u) foreach (Item q in placed) if (Conflict(m, q)) lvl = Math.Max(lvl, q.Level + 1);
                    foreach (Item m in u) { m.Level = lvl; placed.Add(m); }
                }
                // 첫 줄 거리: 기본은 First. 수동정렬 + 가장 안쪽 유지면 이 쪽에서 형상에 가장 가까운 치수의 지금 거리.
                double first = First;
                if (KeepFirst && L.Count > 0) first = Math.Max(0.0, L.Min(i => i.Dist));
                foreach (Item it in L)
                {
                    it.Target = it.Edge + it.Side * (first + it.Level * Pitch);
                    it.Delta = it.Target - it.Pos;
                }
            }
        }

        // 옮기기: 치수 원점을 치수선과 같은 양만큼 (가로 치수는 y, 세로 치수는 x). 옮긴 뒤 다시 읽어 확인.
        // Baseline 세트는 NX 가 세트 간격값으로 줄을 다시 쌓아 낱개 이동을 무시함 (2026-11-25 시험: 첫 치수만 옮겨지고 나머지는 12.7 간격 유지)
        //   → 세트 간격값 = 줄 간격으로 바꾸고, 안쪽(첫) 치수를 옮기면 나머지가 따라옴. Chain 세트는 낱개 이동으로 됨.
        public void Apply(Plan pl, Dictionary<Tag, Point3d> orig, Dictionary<Tag, double> origOffset)
        {
            var inPlan = new HashSet<Tag>(pl.Items.Where(i => i.Side != 0 && Math.Abs(i.Delta) >= 0.005).Select(i => i.D.Tag));
            Part part = pl.Items.Count > 0 ? pl.Items[0].D.OwningPart as Part : null;
            if (part != null && inPlan.Count > 0)
                foreach (DimensionSet ds in part.Annotations.DimensionSets)
                {
                    if (!(ds is BaselineDimension)) continue;
                    try
                    {
                        if (!ds.GetAllSubDimensions().Any(d => inPlan.Contains(d.Tag))) continue;
                        if (Math.Abs(ds.DimensionOffset - Pitch) < 0.005) continue;
                        if (!origOffset.ContainsKey(ds.Tag)) origOffset[ds.Tag] = ds.DimensionOffset;
                        // NXOpen 의 ds.DimensionOffset = 값 은 반영 안 됨, UF 에 치수 태그를 주면 값만 바뀌고 줄은 그대로
                        // → UF 에 세트 태그를 줘야 다시 쌓임 (2026-11-25 시험)
                        ufs.Drf.SetDimensionSetOffset(ds.Tag, Pitch);
                    }
                    catch { }
                }
            foreach (Item it in pl.Items)
            {
                if (it.Side == 0 || Math.Abs(it.Delta) < 0.005) continue;
                Point3d o = it.D.AnnotationOrigin;
                if (!orig.ContainsKey(it.D.Tag)) orig[it.D.Tag] = o;
                double[] n = it.Horiz ? new[] { o.X, o.Y + it.Delta, o.Z } : new[] { o.X + it.Delta, o.Y, o.Z };
                ufs.Drf.SetOrigin(it.D.Tag, n);
                it.Moved = true;
            }
            foreach (Item it in pl.Items)
            {
                if (!it.Moved) continue;
                string why;
                Item now = Read(it.D.OwningPart as Part, it.D, it.V, out why);
                if (now == null || Math.Abs(now.Pos - it.Target) > Done) { it.Off = true; if (now != null) it.Pos = now.Pos; }
            }
        }
        // ================= 치수 세트 (Chain / Baseline) =================
        public class SetPlan
        {
            public bool Chain;                          // true = Chain, false = Baseline
            public int Sub;                             // 수평 / 수직
            public List<Item> M = new List<Item>();     // Chain 은 왼쪽(아래)부터, Baseline 은 짧은(안쪽) 것부터
            public bool Done;                           // 만들고 원래 치수를 지움
        }

        // 세트로 묶을 수 있는 것 찾기. 줄(Level)은 Levels 에서 정한 그대로 쓴다.
        public static List<SetPlan> PlanSets(Part part, Plan pl)
        {
            var res = new List<SetPlan>();
            var inSet = SetMembers(part);
            var cand = pl.Items.Where(i => i.Side != 0 && !i.Off && i.Level >= 0
                                        && (i.Sub == UFConstants.UF_dim_horizontal_subtype || i.Sub == UFConstants.UF_dim_vertical_subtype)
                                        && !inSet.Contains(i.D.Tag));
            foreach (var g in cand.GroupBy(i => i.V.Tag.ToString() + "/" + i.Sub + "/" + i.Side))
            {
                var used = new HashSet<Item>();
                int sub = g.First().Sub;
                // Chain: 같은 줄, 끝이 이어지는 것
                foreach (var lv in g.GroupBy(i => i.Level))
                {
                    var L = lv.OrderBy(i => i.A).ToList();
                    var run = new List<Item> { L[0] };
                    for (int k = 1; k <= L.Count; k++)
                    {
                        if (k < L.Count && Math.Abs(run[run.Count - 1].B - L[k].A) < Tol) { run.Add(L[k]); continue; }
                        if (run.Count >= 2) { res.Add(new SetPlan { Chain = true, Sub = sub, M = run }); used.UnionWith(run); }
                        if (k < L.Count) run = new List<Item> { L[k] };
                    }
                }
                // Baseline: 같은 기준점(왼쪽/아래 끝 먼저, 다음 오른쪽/위 끝), 짧은 것부터 줄이 하나씩 바깥
                foreach (bool byA in new[] { true, false })
                {
                    var rest = g.Where(i => !used.Contains(i)).ToList();
                    foreach (Item seed in rest.OrderBy(i => i.Len))
                    {
                        if (used.Contains(seed)) continue;
                        double key = byA ? seed.A : seed.B;
                        var fam = rest.Where(i => !used.Contains(i) && Math.Abs((byA ? i.A : i.B) - key) < Tol)
                                      .OrderBy(i => i.Len).ToList();
                        var take = new List<Item> { fam[0] };
                        for (int k = 1; k < fam.Count; k++)
                        {
                            Item prev = take[take.Count - 1];
                            if (fam[k].Level == prev.Level + 1 && fam[k].Len > prev.Len + Tol) take.Add(fam[k]);
                            else break;   // NX 는 세트 간격으로 줄을 다시 쌓으므로, 줄이 하나씩 이어진 것만
                        }
                        if (take.Count >= 2) { res.Add(new SetPlan { Chain = false, Sub = sub, M = take }); used.UnionWith(take); }
                    }
                }
            }
            return res;
        }

        static HashSet<Tag> SetMembers(Part part)
        {
            var h = new HashSet<Tag>();
            try
            {
                foreach (DimensionSet ds in part.Annotations.DimensionSets)
                    try { foreach (Dimension d in ds.GetAllSubDimensions()) h.Add(d.Tag); } catch { }
            }
            catch { }
            return h;
        }

        // 세트 만들기: 원래 치수의 연관으로 세트를 새로 만들고, 스타일을 옮긴 뒤 원래 치수를 지움.
        public static string MakeSets(Part part, List<SetPlan> plans, double pitch, out int made)
        {
            made = 0;
            int nc = 0, nb = 0, failed = 0, styleMiss = 0;
            foreach (SetPlan sp in plans)
            {
                DimensionSet ds = null;
                var datas = new List<DimensionData>();
                try
                {
                    bool horiz = sp.Sub == UFConstants.UF_dim_horizontal_subtype;
                    foreach (Item it in sp.M) datas.Add(MakeData(part, it.D));
                    if (sp.Chain)
                    {
                        ChainDimension cs = horiz
                            ? part.Annotations.DimensionSets.CreateHorizontalChainDimension(datas[0], sp.M[0].D.AnnotationOrigin)
                            : part.Annotations.DimensionSets.CreateVerticalChainDimension(datas[0], sp.M[0].D.AnnotationOrigin);
                        ds = cs;
                        for (int k = 1; k < sp.M.Count; k++) cs.AddDimension(datas[k], sp.M[k].D.AnnotationOrigin, false);
                    }
                    else
                    {
                        BaselineDimension bs = horiz
                            ? part.Annotations.DimensionSets.CreateHorizontalBaselineDimension(datas[0], sp.M[0].D.AnnotationOrigin)
                            : part.Annotations.DimensionSets.CreateVerticalBaselineDimension(datas[0], sp.M[0].D.AnnotationOrigin);
                        ds = bs;
                        for (int k = 1; k < sp.M.Count; k++) bs.AddDimension(datas[k], sp.M[k].D.AnnotationOrigin, false);
                        try { ufs.Drf.SetDimensionSetOffset(bs.Tag, pitch); } catch { }   // 세트 태그를 줘야 다시 쌓임
                    }
                    // 새 치수에 원래 치수의 스타일·덧붙인 글자 옮기기 (순서가 같을 때만)
                    Dimension[] subs = ds.GetAllSubDimensions();
                    if (subs != null && subs.Length == sp.M.Count)
                    {
                        for (int k = 0; k < subs.Length; k++) if (!CopyStyle(sp.M[k].D, subs[k])) styleMiss++;
                    }
                    else styleMiss += sp.M.Count;
                    foreach (Item it in sp.M) ufs.Obj.DeleteObject(it.D.Tag);
                    sp.Done = true;
                    made++;
                    if (sp.Chain) nc++; else nb++;
                }
                catch (Exception ex)
                {
                    failed++;
                    if (ds != null && !sp.Done) { try { ufs.Obj.DeleteObject(ds.Tag); } catch { } }   // 반쯤 만든 세트 지우고 원래 치수는 둠
                    try { s.LogFile.WriteLine("UTL_DimArrange: 세트 실패 " + string.Join(",", sp.M.Select(i => i.Name)) + " " + ex.Message); } catch { }
                }
                finally { foreach (DimensionData d in datas) try { d.Dispose(); } catch { } }
            }
            if (plans.Count == 0) return "";
            string r = " · 세트 Chain " + nc + ", Baseline " + nb;
            if (failed > 0) r += " · 세트 실패 " + failed + " (원래 치수 그대로)";
            if (styleMiss > 0) r += " · 스타일을 못 옮긴 치수 " + styleMiss;
            return r;
        }

        static DimensionData MakeData(Part part, Dimension d)
        {
            DimensionData dd = part.Annotations.NewDimensionData();
            dd.SetAssociativity(1, new[] { CopyAssoc(part, d.GetFirstAssociativity()) });
            dd.SetAssociativity(2, new[] { CopyAssoc(part, d.GetSecondAssociativity()) });
            return dd;
        }
        // 원래 치수는 지울 것이므로 연관 정보를 새 객체에 옮겨 담음
        static Associativity CopyAssoc(Part part, Associativity a)
        {
            Associativity n = part.Annotations.NewAssociativity();
            n.FirstObject = a.FirstObject;
            n.SecondObject = a.SecondObject;
            n.ObjectView = a.ObjectView;
            n.PointOption = a.PointOption;
            n.LineOption = a.LineOption;
            n.FirstDefinitionPoint = a.FirstDefinitionPoint;
            n.SecondDefinitionPoint = a.SecondDefinitionPoint;
            n.Angle = a.Angle;
            n.PickPoint = a.PickPoint;
            return n;
        }
        static bool CopyStyle(Dimension from, Dimension to)
        {
            bool ok = true;
            try { to.SetDimensionPreferences(from.GetDimensionPreferences()); } catch { ok = false; }   // 공차·소수 자리 포함
            try { to.SetLineAndArrowPreferences(from.GetLineAndArrowPreferences()); } catch { ok = false; }
            try { to.SetLetteringPreferences(from.GetLetteringPreferences()); } catch { ok = false; }
            try { to.SetAppendedText(from.GetAppendedText()); } catch { ok = false; }
            return ok;
        }

        public static void Restore(Dictionary<Tag, Point3d> orig, Dictionary<Tag, double> origOffset)
        {
            foreach (var kv in origOffset)
                try { ufs.Drf.SetDimensionSetOffset(kv.Key, kv.Value); } catch { }
            origOffset.Clear();
            foreach (var kv in orig)
                try { ufs.Drf.SetOrigin(kv.Key, new[] { kv.Value.X, kv.Value.Y, kv.Value.Z }); } catch { }
            orig.Clear();
        }
    }

    static string F(double v) { return Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture); }
}

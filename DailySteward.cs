// Copyright (C) 2026 xclqnsss
// SPDX-License-Identifier: GPL-3.0-only
extern alias gameplay;
using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using TMPro;
using Text = TMPro.TextMeshProUGUI;
using Anchor = TMPro.TextAlignmentOptions;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Attributes;
using G = gameplay::GameController;
using S = gameplay::CardSlotController;
using P = gameplay::RitePanelShowController;
using CC = gameplay::CardExtensions;
using Keyboard = UnityEngine.InputSystem.Keyboard;
using Inputs = UnityEngine.InputSystem.InputSystem;
using InputEventPtr = UnityEngine.InputSystem.LowLevel.InputEventPtr;
using InputDevice = UnityEngine.InputSystem.InputDevice;
using EscapeListener = Il2CppSystem.Action<UnityEngine.InputSystem.LowLevel.InputEventPtr,UnityEngine.InputSystem.InputDevice>;

[BepInPlugin("local.sultan.daily","Daily Steward","1.11.2")]
public class Steward : BasePlugin {
    internal static Steward Self;
    internal static ConfigEntry<bool> confirm,filter,fastBath,fastHome,fastBooks;
    internal static ConfigEntry<string> ledgerPosition;
    public override void Load(){
        Self=this;
        try{RemoveStagedCopies(Paths.BepInExRootPath);}
        catch(Exception e){Log.LogWarning("Workshop cleanup skipped: "+e.Message);}
        ledgerPosition=Config.Bind("Layout","LedgerPosition","28,218","今日事务距画布左上角的位置，拖动标题后保存。");
        confirm=Config.Bind("Daily","ConfirmEndTurn",true,"有未办事务时，在原版时钟动作开始前确认。");
        filter=Config.Bind("Daily","FilterUnavailable",true,"过回合时忽略人手不足的任务，排除人物视为保留。");
        fastBath=Config.Bind("Daily","FastBath",true,"浴场使用快速结算显示。");
        fastHome=Config.Bind("Daily","FastHome",true,"治理家业使用快速结算显示。");
        fastBooks=Config.Bind("Daily","FastBooks",true,"书店、淘书和学会藏书室快速结算，保留特殊事件和徽章升级剧情。");
        AppDomain.CurrentDomain.SetData("local.sultan.daily.slotScore",new Func<Rite,int,Func<Card,int>>(Board.SlotScore));
        AddComponent<Board>();
        Log.LogInfo("Turn confirmation ready; no GameController patch");
    }

    // Legacy preloaders stage all three files even if only one has changed.
    // Never touch a transaction, a backup, a link, or a file that differs from the live plugin.
    internal static void RemoveStagedCopies(string root){
        static bool Linked(string path)=>(System.IO.File.GetAttributes(path)&System.IO.FileAttributes.ReparsePoint)!=0;
        string state=System.IO.Path.Combine(root,"DailyStewardUpdate");
        string plugins=System.IO.Path.Combine(root,"plugins");
        string gate=System.IO.Path.Combine(state,"sync.lock");
        if(!System.IO.File.Exists(gate)||!System.IO.File.Exists(System.IO.Path.Combine(state,"installed.txt"))||
           Linked(root)||Linked(state)||Linked(plugins)||Linked(gate))return;
        using var guard=System.IO.File.Open(gate,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.None);
        if(System.IO.File.Exists(System.IO.Path.Combine(state,"pending")))return;
        foreach(string file in new[]{"DailySteward.dll","FateFilters.dll","HandOrder.dll"}){
            string copy=System.IO.Path.Combine(state,file+".new"),live=System.IO.Path.Combine(plugins,file);
            if(!System.IO.File.Exists(copy)||!System.IO.File.Exists(live)||Linked(copy)||Linked(live))continue;
            var size=new System.IO.FileInfo(copy).Length;
            if(size<=0||size>32*1024*1024||size!=new System.IO.FileInfo(live).Length)continue;
            if(System.IO.File.ReadAllBytes(copy).AsSpan().SequenceEqual(System.IO.File.ReadAllBytes(live)))
                System.IO.File.Delete(copy);
        }
    }
}

public partial class Board : MonoBehaviour {
    public Board(IntPtr ptr):base(ptr){}
    static readonly Dictionary<int,string> names=new(){
        {5001025,"消除罪证"},{5000009,"消除妻子不满"},
        {5002006,"书店买书"},{5001501,"浴场打探"},{5000001,"治理家业"},
        {5000133,"黄金鸟看守"},{5000132,"建黄金鸟屋"},{5006009,"购买黄金鸟"},
        {5002036,"城外淘书"},{5002037,"上城淘书"},{5002038,"黑街淘书"},
        {5000060,"扩建热气球场"},{5000135,"热气球升降场"},{5001001,"派人上朝"},
        {5000134,"鳄鱼池"},{5000136,"黄金猫爬架"},{5000789,"纺织教室"},
        {5004001,"探索黑街"},{5003025,"酒馆拳斗"},{5008123,"冒险者酒吧"},
        {5006677,"苗圃"},{5006685,"造币"},{5000140,"群星的研究"}
    };
    // Raw config files use display names. The live game stores tag.json codes
    // both on cards (including equipment) and in TagTipsUp.tips.
    static readonly string[] stats={"wisdom","social","charm","battle","physique","magic","survival","conceal"};
    [HideFromIl2Cpp]
    static string StatCode(string name)=>name switch {
        "智慧"=>"wisdom","社交"=>"social","魅力"=>"charm","战斗"=>"battle",
        "体魄"=>"physique","魔力"=>"magic","生存"=>"survival","隐匿"=>"conceal",
        _=>stats.Contains(name)?name:null
    };
    static readonly Color gold=new Color(.98f,.81f,.49f),bronze=new Color(.12f,.104f,.067f,.92f);
    static readonly Color muted=new Color(.77f,.75f,.64f),tint=new Color(.19f,.135f,.062f,.51f);
    GameObject root,box,modal,fill,pin,pager;
    Text pinText,pageText;
    int page;
    const int PageSize=8;
    static readonly HashSet<int> overrides=new();
    static string Prefs=>System.IO.Path.Combine(BepInEx.Paths.ConfigPath,"DailySteward.tasks.txt");
    [HideFromIl2Cpp]
    static bool Tracked(int id)=>names.ContainsKey(id)^overrides.Contains(id);
    [HideFromIl2Cpp]
    void Toggle(){
        var g=G.Inst;
        if(!g||!g.HasRitePanelShow()||modal.activeSelf)return;
        var r=g.ritePanel.Current;if(r==null||r.id<=0)return;
        var next=new HashSet<int>(overrides);
        if(!next.Remove(r.id))next.Add(r.id);
        System.IO.File.WriteAllLines(Prefs,next.OrderBy(x=>x).Select(x=>x.ToString()));
        overrides.Clear();overrides.UnionWith(next);
        page=0;refresh=0;
    }
    TMP_FontAsset font;
    Text title,actionText;
    const float Left=28,Top=218,PanelWidth=264,ContentWidth=240,RowHeight=28;
    static readonly Color brass=new Color(.73f,.56f,.28f,.88f),ivory=new Color(1f,.93f,.75f);
    static readonly Color shade=new Color(.042f,.067f,.062f,.925f),jade=new Color(.047f,.147f,.135f,.97f);
    Text remaining,settingsLabel,sudanReset,bothReset;
    float sudanMessageUntil;
    GameObject foldStroke;
    readonly GameObject[] notices=new GameObject[PageSize];
    readonly Text[] states=new Text[PageSize],subjects=new Text[PageSize],peopleCounts=new Text[PageSize];
    G styledFor;
    readonly List<Text> hudLabels=new();
    RectTransform ledgerRect,canvasRect;
    Canvas ledgerCanvas;
    Vector2 ledgerPosition=new Vector2(Left,Top),dragStart;
    int dragPointer=int.MinValue;
    bool ready,folded,failed;
    float refresh,until;
    G pending,clockOwner;
    Button clockButton;
    Button.ButtonClickedEvent originalTurn,turnGate;
    IntPtr pendingPlayer;
    float ignoreClockUntil;
    bool clockError;
    int round;
    [HideFromIl2Cpp]
    GameObject Node(Transform parent,string id,float x,float y,float w,float h,float anchorX=0,float anchorY=1){
        var go=new GameObject(id,new Il2CppSystem.Type[]{Il2CppType.Of<RectTransform>()});
        var r=go.GetComponent<RectTransform>();
        r.SetParent(parent,false);
        r.anchorMin=r.anchorMax=new Vector2(anchorX,anchorY);
        r.pivot=new Vector2(0,1);
        r.sizeDelta=new Vector2(w,h); r.anchoredPosition=new Vector2(x,-y);
        return go;
    }
    [HideFromIl2Cpp]
    Text Label(GameObject parent,string value,int size,Color c,Anchor alignment){
        var t=Node(parent.transform,"Label",0,0,0,0).AddComponent<Text>();
        t.rectTransform.anchorMin=Vector2.zero;t.rectTransform.anchorMax=Vector2.one;
        t.rectTransform.offsetMin=Vector2.zero;t.rectTransform.offsetMax=Vector2.zero;
        t.font=font;t.fontSize=size;t.color=c;t.alignment=alignment;
        t.raycastTarget=false;t.text=value;t.richText=true;
        return t;
    }
    [HideFromIl2Cpp]
    Text Btn(GameObject go,string caption,Color bg,Action click){
        var im=go.AddComponent<Image>();im.color=bg;
        var btn=go.AddComponent<Button>();btn.targetGraphic=im;
        btn.onClick.AddListener((UnityEngine.Events.UnityAction)(Action)(()=>{
            try{click();}catch(Exception e){Steward.Self.Log.LogError(e);Notify("请手动安排");}
        }));
        return Label(go,caption,20,Color.white,Anchor.Center);
    }
    // All trim is decorative. Only the real controls may intercept map clicks.
    [HideFromIl2Cpp]
    GameObject Trim(GameObject parent,float x,float y,float w,float h,Color color,float ax=0,float ay=1,bool diamond=false){
        var go=Node(parent.transform,"Trim",x,y,w,h,ax,ay);
        var image=go.AddComponent<Image>();image.raycastTarget=false;image.color=color;
        if(diamond){
            var r=go.GetComponent<RectTransform>();
            r.pivot=new Vector2(.5f,.5f);
            r.localRotation=Quaternion.Euler(0,0,45);
        }
        return go;
    }
    [HideFromIl2Cpp]
    void Frame(GameObject go,float width,bool ornate){
        var edge=ornate?brass:new Color(.73f,.56f,.28f,.58f);
        foreach(int end in new[]{0,1}){
            Trim(go,4,end==1?2:-3,width-8,1,edge,0,end);
            var side=Trim(go,end==1?width-3:2,0,1,0,edge).GetComponent<RectTransform>();
            side.anchorMin=Vector2.zero;side.anchorMax=new Vector2(0,1);
            side.offsetMin=new Vector2(end==1?width-3:2,5);
            side.offsetMax=new Vector2(end==1?width-2:3,-5);
            if(!ornate)continue;
            foreach(int x in new[]{5,(int)width-5}){
                float y=end==1?5:-5;
                Trim(go,x,y,7,7,brass,0,end,true);
                Trim(go,x,y,4,4,shade,0,end,true);
                Trim(go,x,y,2,2,gold,0,end,true);
            }
        }
    }
    [HideFromIl2Cpp]
    void LedgerFrame(GameObject go,float width){
        Frame(go,width,true);
        Trim(go,6,6,width-12,36,tint);
        Trim(go,12,42,width-24,1,brass);
        Trim(go,width/2,42,5,5,gold,0,1,true);
    }
    [HideFromIl2Cpp]
    Text PageHeading(GameObject go,float width,string caption){
        go.AddComponent<Image>().color=shade;
        LedgerFrame(go,width);
        var head=Label(Node(go.transform,"Heading",16,5,width-32,37),caption,21,ivory,Anchor.Center);
        hudLabels.Add(head);
        return head;
    }
    [HideFromIl2Cpp]
    Text LedgerButton(GameObject go,string caption,Action click,bool primary,int size=0){
        var label=Btn(go,caption,primary?jade:bronze,click);
        var width=go.GetComponent<RectTransform>().sizeDelta.x;
        Frame(go,width,false);
        bool ornate=width>=132;
        if(ornate){
            Trim(go,13,0,5,5,brass,0,.5f,true);
            Trim(go,-13,0,5,5,brass,1,.5f,true);
        }
        float inset=ornate?20:6;
        label.rectTransform.offsetMin=new Vector2(inset,0);
        label.rectTransform.offsetMax=new Vector2(-inset,0);
        label.fontSize=size>0?size:primary?20:17;
        label.fontSizeMax=label.fontSize;label.fontSizeMin=13;
        label.enableWordWrapping=false;label.enableAutoSizing=true;
        label.overflowMode=TextOverflowModes.Ellipsis;
        label.color=primary?ivory:gold;
        hudLabels.Add(label);
        return label;
    }
    [HideFromIl2Cpp]
    void SetChoice(Text label,bool on){
        label.color=on?ivory:muted;
        label.transform.parent.GetComponent<Image>().color=on?jade:bronze;
    }
    [HideFromIl2Cpp]
    Text SettingRow(GameObject go,string caption,Action click){
        var value=LedgerButton(go,"",click,false,17);
        value.alignment=Anchor.MidlineRight;
        float width=go.GetComponent<RectTransform>().sizeDelta.x;
        var name=Label(Node(go.transform,"Name",22,0,width-120,go.GetComponent<RectTransform>().sizeDelta.y),
            caption,17,ivory,Anchor.MidlineLeft);
        name.enableWordWrapping=false;name.enableAutoSizing=true;name.fontSizeMin=14;name.fontSizeMax=17;
        hudLabels.Add(name);
        return value;
    }
    [HideFromIl2Cpp]
    void MatchHud(G g){
        if(styledFor==g)return;
        styledFor=g;
        try{
            var heading=g.transform.Find("RoundNumber BG/RoundNumberTitle");
            var sample=heading?heading.GetComponent<Text>():null;
            var display=sample&&sample.font?sample.font:font;
            var counter=g.transform.Find("RoundNumber BG/RoundNumber");
            var number=counter?counter.GetComponent<Text>():null;
            var digits=number&&number.font?number.font:font;
            title.font=settingsLabel.font=actionText.font=sweepText.font=display;
            foreach(var label in hudLabels)if(label)label.font=display;
            for(int i=0;i<PageSize;i++){
                subjects[i].font=display;
                peopleCounts[i].font=digits;
                reviewNames[i].font=display;
                reviewStaff[i].font=digits;
            }
            Steward.Self.Log.LogInfo("Daily HUD fonts: "+display.name+" / "+digits.name);
        }catch(Exception e){Steward.Self.Log.LogWarning("Using fallback HUD font: "+e.Message);}
    }
    [HideFromIl2Cpp]
    GameObject TaskRow(Transform parent,float x,float y,float width,float height,
        out Text status,out Text name,out Text staff){
        var row=Node(parent,"Task",x,y,width,height);
        status=Label(Node(row.transform,"Status",0,0,42,height),"待办",15,gold,Anchor.Center);
        name=Label(Node(row.transform,"Name",49,0,width-94,height),"",18,ivory,Anchor.MidlineLeft);
        name.enableWordWrapping=false;
        name.overflowMode=TextOverflowModes.Ellipsis;
        staff=Label(Node(row.transform,"Staff",width-45,0,41,height),"",18,gold,Anchor.MidlineRight);
        row.SetActive(false);
        return row;
    }
    [HideFromIl2Cpp]
    void BuildLedger(){
        box=Node(root.transform,"Daily",Left,Top,PanelWidth,228);
        var bg=box.AddComponent<Image>();bg.color=shade;bg.raycastTarget=false;
        LedgerFrame(box,PanelWidth);
        ledgerRect=box.GetComponent<RectTransform>();
        var fold=Node(box.transform,"Fold",5,4,193,39);
        title=Btn(fold,"今日事务",Color.clear,()=>{folded=!folded;refresh=0;});
        BindDrag(fold);
        title.color=ivory;title.fontSize=21;
        title.rectTransform.offsetMin=new Vector2(26,0);title.alignment=Anchor.MidlineLeft;
        Trim(fold,13,0,11,11,brass,0,.5f,true);
        Trim(fold,13,0,9,9,shade,0,.5f,true);
        Trim(fold,9,-1,8,2,gold,0,.5f);
        foldStroke=Trim(fold,12,-4,2,8,gold,0,.5f);
        remaining=Label(Node(fold.transform,"Count",115,0,77,39),"",16,gold,Anchor.Center);
        Trim(box,199,14,1,20,brass);
        settingsLabel=Btn(Node(box.transform,"Settings",201,4,58,39),"设置",Color.clear,OpenSettings);
        settingsLabel.fontSize=17;settingsLabel.color=gold;
        for(int i=0;i<PageSize;i++){
            notices[i]=TaskRow(box.transform,12,48+i*RowHeight,ContentWidth,RowHeight,
                out states[i],out subjects[i],out peopleCounts[i]);
        }
        fill=Node(box.transform,"Assign",12,0,120,40);
        actionText=LedgerButton(fill,"一键上人",Assign,true,18);
        pin=Node(box.transform,"Track",140,0,112,40);
        pinText=LedgerButton(pin,"加入提醒",Toggle,false);
        dress=Node(box.transform,"Dress",12,0,ContentWidth,40);
        dressText=LedgerButton(dress,"全队穿装",DressTeam,true,17);
        pager=Node(box.transform,"Page",12,0,ContentWidth,34);
        pageText=LedgerButton(pager,"下一页",()=>{page++;refresh=0;},false);
    }
    [HideFromIl2Cpp]
    void Build(){
        var fonts=Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
        for(int i=0;i<fonts.Length;i++){
            var candidate=fonts[i];
            if(candidate&&candidate.HasCharacter((int)'日')&&candidate.HasCharacter((int)'人')){
                font=candidate;break;
            }
        }
        if(!font&&Time.unscaledTime<12)return;
        if(!font)font=TMP_Settings.defaultFontAsset;
        if(!font)return;
        Steward.Self.Log.LogInfo("UI font: "+font.name);
        root=new GameObject("Daily Steward",new Il2CppSystem.Type[]{Il2CppType.Of<RectTransform>()});
        UnityEngine.Object.DontDestroyOnLoad(root);
        var canvas=root.AddComponent<Canvas>();canvas.renderMode=RenderMode.ScreenSpaceOverlay;canvas.sortingOrder=30500;
        ledgerCanvas=canvas;canvasRect=root.GetComponent<RectTransform>();
        root.AddComponent<GraphicRaycaster>();
        var scaler=root.AddComponent<CanvasScaler>();scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution=new Vector2(1920,1080);scaler.screenMatchMode=CanvasScaler.ScreenMatchMode.Expand;
        BuildLedger();
        if(System.IO.File.Exists(Prefs)){
            foreach(var line in System.IO.File.ReadAllLines(Prefs))
                if(int.TryParse(line,out int id)&&id>0)overrides.Add(id);
        }
        modal=Node(root.transform,"Overlay",0,0,0,0);
        var rt=modal.GetComponent<RectTransform>();rt.anchorMin=Vector2.zero;rt.anchorMax=Vector2.one;rt.offsetMin=rt.offsetMax=Vector2.zero;
        modal.AddComponent<Image>().color=new Color(0,0,0,.6f);
        BuildReview();
        BuildSweep();
        BuildExclusions();
        BuildSettings();
        Cancel();box.SetActive(false);ready=true;
        Steward.Self.Log.LogInfo("Canvas, Chinese font, buttons and modal ready");
    }
    // One-based deployable character slots. Exclude NPCs, tribute and supplies.
    static readonly Dictionary<int,int[]> seats=new(){
        {5001025,new[]{2,3}},{5000009,new[]{3}},
        {5002006,new[]{1}},{5001501,new[]{1}},{5000001,new[]{1,2}},
        {5000133,new[]{2}},{5000132,Array.Empty<int>()},{5006009,new[]{1}},
        {5002036,new[]{2}},{5002037,new[]{2}},{5002038,new[]{2}},
        {5000060,Array.Empty<int>()},{5000135,new[]{2}},{5001001,new[]{5}},
        {5000134,Array.Empty<int>()},{5000136,new[]{2}},{5000789,new[]{2}},
        {5004001,new[]{1,2}},{5003025,new[]{1}},{5008123,Array.Empty<int>()},
        {5006677,new[]{1}},{5006685,new[]{1,2,4}},{5000140,new[]{2,3}}
    };
    static readonly HashSet<int> unknown=new();
    [HideFromIl2Cpp]
    static int[] SeatsFor(int id){
        if(seats.TryGetValue(id,out var known))return known;
        if(!unknown.Add(id))return null;
        try{
            var path=System.IO.Path.Combine(BepInEx.Paths.GameRootPath,"Sultan's Game_Data","StreamingAssets","config","rite",id+".json");
            if(!System.IO.File.Exists(path))return null;
            var text=Regex.Replace(System.IO.File.ReadAllText(path),@"//[^\r\n]*","");
            int start=text.LastIndexOf("\"cards_slot\"",StringComparison.Ordinal);
            if(start<0)return null;
            var parts=Regex.Split(text.Substring(start),@"""s(\d+)""\s*:\s*\{\s*(?=""(?:guid|condition)"")");
            if(parts.Length<3)return null;
            var found=new List<int>();
            for(int i=1;i+1<parts.Length;i+=2){
                var part=parts[i+1];
                if(Regex.IsMatch(part,@"""(?:open_adsorb|is_enemy)""\s*:\s*(?:1|true)"))continue;
                var cond=Regex.Split(part,@"""(?:open_adsorb|is_key|is_empty|is_enemy|text)""\s*:")[0];
                if(Regex.IsMatch(cond,@"""type""\s*:\s*""char"""))found.Add(int.Parse(parts[i]));
                else if(!Regex.IsMatch(cond,@"""type""\s*:\s*""(?:item|sudan)"""))return null;
            }
            return seats[id]=found.ToArray();
        }catch(Exception ex){Steward.Self.Log.LogWarning(ex.Message);return null;}
    }
    [HideFromIl2Cpp]
    static string Staffing(Rite r){
        var indices=SeatsFor(r.id);
        if(indices==null)return "?/?";
        var cards=r.cards;
        int count=0;
        foreach(int slot in indices){
            if(cards==null||slot>cards.Count)continue;
            var c=cards[slot-1];
            if(c!=null&&CardExtensions.IsChar(c))count++;
        }
        return count+"/"+indices.Length;
    }
    [HideFromIl2Cpp]
    static void CardReminder(Player p,List<(string,bool,string)> rows,int id,int cardId,int count,Availability available){
        if(!Tracked(id))return;
        Rite active=null;
        var rites=p.rites;
        for(int i=0;i<rites.Count;i++){
            var r=rites[i];
            if(r==null||r.IsCleaned||!r.is_show||r.id!=id)continue;
            if(active==null||!r.start)active=r;
            var placed=r.cards;
            for(int j=0;placed!=null&&j<placed.Count;j++){
                var c=placed[j];
                if(c!=null&&c.id==cardId)count+=Math.Max(1,c.count);
            }
        }
        if(count==0&&active==null)return;
        if(available!=null&&!available.CanStaff(active,id))return;
        string title=names[id];
        if(count>1)title+="×"+Math.Min(99,count);
        rows.Add((title,active!=null&&active.start,active==null?"0/"+seats[id].Length:Staffing(active)));
    }
    [HideFromIl2Cpp]
    static List<(string name,bool done,string staff)> Read(Player p,Availability available=null){
        var result=new List<(string,bool,string)>();
        int evidence=0,complaints=0;
        if(available!=null){evidence=available.evidence;complaints=available.complaints;}
        else if(Tracked(5001025)||Tracked(5000009)){
            var hand=p.cards;
            int length=hand?.Count??0;
            for(int i=0;i<length;i++){
                var c=hand[i];if(c==null)continue;
                int id=c.id;
                if((id!=2000558&&id!=2000083)||!CardExtensions.IsHandCard(c))continue;
                if(id==2000558)evidence+=Math.Max(1,c.count);
                else complaints+=Math.Max(1,c.count);
            }
        }
        CardReminder(p,result,5001025,2000558,evidence,available);
        CardReminder(p,result,5000009,2000083,complaints,available);
        var rites=p.rites;
        for(int i=0;i<rites.Count;i++){
            var r=rites[i];if(r==null||r.id==5001025||r.id==5000009||!Tracked(r.id)||r.IsCleaned||!r.is_show)continue;
            if(!names.TryGetValue(r.id,out var name)){
                name=System.Text.RegularExpressions.Regex.Replace(r.data?.name??"","<[^>]*>","").Trim();
                if(name.Length==0)name=r.id.ToString();
                if(name.Length>7)name=name.Substring(0,6)+"…";
            }
            bool done=r.start;
            if(r.id==5001001){
                var cards=r.cards;
                done=r.start&&cards!=null&&cards.Count>=5&&cards[4]!=null&&CardExtensions.IsChar(cards[4]);
            }else if(r.id==5000133||r.id==5000001){
                done=false;var cards=r.cards;
                for(int j=0;cards!=null&&j<cards.Count;j++){
                    var c=cards[j];if(c!=null&&CardExtensions.IsChar(c)){done=r.start;break;}
                }
            }else if(!names.ContainsKey(r.id)&&r.data!=null&&r.data.auto_begin){
                var cards=r.cards;var defs=r.data.cards_slot;
                bool manual=false,filled=false;
                for(int j=0;defs!=null&&cards!=null&&j<cards.Count;j++){
                    string key="s"+(j+1);
                    if(!defs.ContainsKey(key))continue;
                    var slot=defs[key];if(slot==null||slot.open_adsorb||slot.is_enemy)continue;
                    manual=true;if(cards[j]!=null)filled=true;
                }
                done=manual?filled:cards!=null&&Enumerable.Range(0,cards.Count).Any(j=>cards[j]!=null);
            }
            if(!done&&available!=null&&!available.CanStaff(r,r.id))continue;
            result.Add((name,done,Staffing(r)));
        }
        return result;
    }
    [HideFromIl2Cpp]
    List<(string name,string staff)> Missing(Player p){
        Availability available=null;
        if(Steward.filter.Value){
            try{available=new Availability(p,UsePass(5001501));}
            catch(Exception ex){Steward.Self.Log.LogWarning("Reminder fallback: "+ex.Message);}
        }
        var seen=new HashSet<string>();
        return Read(p,available).Where(a=>!a.done&&seen.Add(a.name)).Select(a=>(a.name,a.staff)).ToList();
    }
    // Created once on a turn-end request, never during the normal HUD refresh.
    sealed class Availability {
        readonly List<Card> people=new(),items=new();
        public int evidence,complaints;
        bool bathPass,freeWife;
        public Availability(Player p,bool useBathPass){
            var hand=p.cards;
            var occupied=new HashSet<int>();
            var rites=p.rites;
            for(int i=0;i<rites.Count;i++){
                var r=rites[i];if(r==null||r.IsCleaned)continue;
                var seated=r.cards;
                for(int j=0;seated!=null&&j<seated.Count;j++){
                    var c=seated[j];if(c!=null)occupied.Add(c.uid);
                }
            }
            for(int i=0;hand!=null&&i<hand.Count;i++){
                var c=hand[i];
                if(c==null||occupied.Contains(c.uid)||!CardExtensions.IsHandCard(c))continue;
                if(CardExtensions.IsChar(c)){
                    if(CardExtensions.GetTag(c,"wife",false)>0)freeWife=true;
                    if(!Excluded(c))people.Add(c);
                }else{
                    if(c.id==2000558)evidence+=Math.Max(1,c.count);
                    if(c.id==2000083)complaints+=Math.Max(1,c.count);
                    if(useBathPass&&c.id==2000524)bathPass=true;
                    items.Add(c);
                }
            }
        }
        public bool CanStaff(Rite r,int id){
            try{return CheckSlots(r,id);}
            catch(Exception ex){
                Steward.Self.Log.LogWarning("Reminder "+id+": "+ex.Message);
                return true; // Unrecognized conditions must not hide a warning.
            }
        }
        bool CheckSlots(Rite r,int id){
            // Evidence and discontent are tracked even before their rite is created.
            if(r==null)return id==5000009?freeWife&&people.Any(c=>PersonKey(c)==Hero):people.Count>0;
            var positions=SeatsFor(id);
            if(positions==null||r.data?.cards_slot==null)return true;
            var defs=r.data.cards_slot;
            if(id==5000009&&At(r,1)==null&&!freeWife)return false;
            // No remaining staff: keep already arranged work that just needs Start.
            bool placed=positions.Any(k=>At(r,k)!=null);
            if(!placed&&people.Count==0)return false;
            bool Fits(int k,Card c){
                var slot=defs["s"+k];
                return RiteExtensions.CanPutCard(slot,new ConditionContext(r,null,null,c,false,false));
            }
            // The built-in facilities that take only objects all use slot 2.
            if(positions.Length==0){
                if(id is not (5000132 or 5000060 or 5000134 or 5008123))return true;
                return At(r,2)!=null||items.Any(c=>Fits(2,c));
            }
            var must=new List<List<int>>();
            bool optional=false;
            foreach(int k in positions){
                if(At(r,k)!=null)continue;
                if(!defs.ContainsKey("s"+k))return true;
                var slot=defs["s"+k];
                if(slot==null||slot.is_enemy||slot.open_adsorb)return true;
                bool required=!slot.is_empty||slot.is_key!=0;
                // Cat stand and nursery also accept certain non-character cards.
                if((id==5000136||id==5006677)&&items.Any(c=>Fits(k,c))){optional=true;continue;}
                if(!required&&(placed||optional))continue;
                var matches=new List<int>();
                foreach(var c in people){
                    if(id==5000133&&c.id==2000461)continue;
                    // The bath permits non-nobles once its pass is in the payment slot.
                    if(!Fits(k,c)&&!(id==5001501&&k==1&&bathPass&&At(r,2)==null))continue;
                    matches.Add(c.uid);
                    if(!required||positions.Length==1)break;
                }
                if(required){
                    if(matches.Count==0)return false;
                    must.Add(matches);
                }else if(matches.Count>0)optional=true;
            }
            if(must.Count>0)return must.Count==1||Capacity(must,new HashSet<int>())==must.Count;
            return placed||optional;
        }
    }
    const float ReviewWidth=432,ReviewTop=52,ReviewLine=32,ReviewFoot=118;
    readonly GameObject[] reviewRows=new GameObject[PageSize];
    readonly Text[] reviewNames=new Text[PageSize],reviewStaff=new Text[PageSize];
    RectTransform reviewPanel,reviewFooter,reviewPager;
    Text reviewCount,reviewPageText;
    List<(string name,string staff)> reviewItems;
    int reviewPage;
    [HideFromIl2Cpp]
    void BuildReview(){
        // Independent of the reminder list. This notice must never intercept the next click.
        retryHint=Node(root.transform,"TurnRetry",-252,110,504,74,.5f,1);
        var bg=retryHint.AddComponent<Image>();bg.color=shade;bg.raycastTarget=false;
        Trim(retryHint,0,0,504,2,brass);
        Trim(retryHint,0,72,504,2,brass);
        Label(retryHint,"待办提醒加载失败，本回合尚未结束\n请检查待办，10 秒内再点「下一天」可继续",18,gold,Anchor.Center);
        retryHint.SetActive(false);
        var panel=Node(modal.transform,"Review",0,0,ReviewWidth,300,.5f,.5f);
        reviewPanel=panel.GetComponent<RectTransform>();
        reviewPanel.pivot=new Vector2(.5f,.5f);
        var heading=PageHeading(panel,ReviewWidth,"今日事务");
        heading.alignment=Anchor.MidlineLeft;
        heading.rectTransform.offsetMin=new Vector2(18,0);
        Trim(panel,21,24,9,9,brass,0,1,true);
        Trim(panel,21,24,5,5,shade,0,1,true);
        Trim(panel,21,24,3,3,gold,0,1,true);
        reviewCount=Label(Node(panel.transform,"Count",ReviewWidth-154,5,132,37),"",17,gold,Anchor.MidlineRight);
        for(int i=0;i<PageSize;i++)
            reviewRows[i]=TaskRow(panel.transform,18,ReviewTop+i*ReviewLine,ReviewWidth-36,ReviewLine,
                out _,out reviewNames[i],out reviewStaff[i]);
        var pages=Node(panel.transform,"Pages",0,0,ReviewWidth,44);
        reviewPager=pages.GetComponent<RectTransform>();
        LedgerButton(Node(pages.transform,"Prev",18,4,113,36),"上一页",()=>ReviewStep(-1),false);
        reviewPageText=Label(Node(pages.transform,"Index",131,4,170,36),"",17,gold,Anchor.Center);
        LedgerButton(Node(pages.transform,"Next",301,4,113,36),"下一页",()=>ReviewStep(1),false);
        var footer=Node(panel.transform,"Footer",0,0,ReviewWidth,ReviewFoot);
        reviewFooter=footer.GetComponent<RectTransform>();
        Trim(footer,18,8,ReviewWidth-36,1,brass);
        Trim(footer,ReviewWidth/2,8,5,5,gold,0,1,true);
        hudLabels.Add(Label(Node(footer.transform,"Question",18,13,ReviewWidth-36,40),
            "确定要进入下一回合吗？",18,ivory,Anchor.Center));
        LedgerButton(Node(footer.transform,"Return",18,56,193,46),"返回安排",Cancel,true,19);
        LedgerButton(Node(footer.transform,"Continue",221,56,193,46),"仍然结束回合",Continue,false,18);
    }
    [HideFromIl2Cpp]
    void DrawReview(int step){
        int count=reviewItems?.Count??0;
        if(count==0)return;
        int pages=(count+PageSize-1)/PageSize;
        // Balance the rows and keep both confirmation buttons stationary while paging.
        int size=(count+pages-1)/pages;
        reviewPage=(reviewPage+step+pages)%pages;
        reviewCount.text=count+" 项待办";
        for(int i=0;i<PageSize;i++){
            int j=reviewPage*size+i;
            bool show=i<size&&j<count;
            reviewRows[i].SetActive(show);
            if(!show)continue;
            var entry=reviewItems[j];
            reviewNames[i].text=entry.name;
            reviewStaff[i].text=entry.staff=="0/0"?"":entry.staff;
        }
        float bottom=ReviewTop+size*ReviewLine;
        reviewPager.gameObject.SetActive(pages>1);
        if(pages>1){
            reviewPager.anchoredPosition=new Vector2(0,-bottom);
            reviewPageText.text=(reviewPage+1)+" / "+pages;
            bottom+=44;
        }
        reviewFooter.anchoredPosition=new Vector2(0,-bottom);
        reviewPanel.sizeDelta=new Vector2(ReviewWidth,bottom+ReviewFoot);
    }
    GameObject retryHint;
    float retryUntil;
    [HideFromIl2Cpp]
    void Cancel(){
        pending=null;pendingPlayer=IntPtr.Zero;reviewItems=null;retryUntil=0;
        if(modal)modal.SetActive(false);
        if(retryHint)retryHint.SetActive(false);
    }
    [HideFromIl2Cpp]
    bool TurnBlocked(G g)=>running||homePending||(options&&options.activeSelf)||(roster&&roster.activeSelf)||
        (menu&&menu.activeSelf)||Busy(g)||(g.NextRoundMask&&g.NextRoundMask.activeInHierarchy);
    [HideFromIl2Cpp]
    bool ClockReady(G g)=>g&&g==G.Inst&&g==clockOwner&&!g.GameOver&&g.isActiveAndEnabled&&
        clockButton&&clockButton.isActiveAndEnabled&&clockButton.IsInteractable()&&
        clockButton.onClick.Pointer==turnGate.Pointer;
    [HideFromIl2Cpp]
    bool CanRetry(G g)=>Time.unscaledTime<retryUntil&&SameTurn(g)&&ClockReady(g)&&
        !TurnBlocked(g)&&!g.HasRitePanelShow()&&!g.HasCardInfoShow();
    [HideFromIl2Cpp]
    void ReviewFailed(Exception error){
        // The first failed click never advances time. Keep only this player's turn for one retry.
        reviewItems=null;
        if(modal)modal.SetActive(false);
        float now=Time.unscaledTime;
        ignoreClockUntil=now+.8f;retryUntil=now+10f;
        if(retryHint)retryHint.SetActive(true);
        Steward.Self.Log.LogWarning("Turn reminder failed: "+error);
    }
    [HideFromIl2Cpp]
    void ReviewStep(int step){
        if(!SameTurn(G.Inst)||retryUntil>0){Cancel();return;}
        try{DrawReview(step);}
        catch(Exception error){ReviewFailed(error);}
    }
    [HideFromIl2Cpp]
    bool Check(G g){
        if(modal&&modal.activeSelf)return false;
        if(retryUntil>0){
            bool proceed=CanRetry(g);
            Cancel();
            if(proceed)return true;
        }
        if(TurnBlocked(g))return false;
        var p=Common.Player;if(p==null)return false;
        if(!Steward.confirm.Value)return true;
        pending=g;pendingPlayer=p.Pointer;round=p.round;
        try{
            reviewItems=Missing(p);
            if(reviewItems.Count==0){Cancel();return true;}
            reviewPage=0;DrawReview(0);
            modal.SetActive(true);
        }catch(Exception error){ReviewFailed(error);}
        return false;
    }
    // MainUI/Next Round runs OnNextRound and four SetActive callbacks in order.
    // Hold the complete click, including the night animation, until confirmation.
    [HideFromIl2Cpp]
    void BindClock(G g){
        if(clockError||(clockOwner==g&&clockButton))return;
        try{AttachClock(g);}
        catch(Exception e){
            clockError=true;
            Steward.Self.Log.LogWarning("Turn confirmation unavailable; leaving original button intact. "+e);
        }
    }
    [HideFromIl2Cpp]
    void AttachClock(G g){
        var node=g.transform.Find("Next Round");
        if(!node)return;
        var button=node.GetComponent<Button>();if(!button)return;
        var original=button.onClick;
        var events=original.m_PersistentCalls.m_Calls;
        int count=events.Count;
        if(count==0||events[0].m_MethodName!="OnNextRound"||events[0].m_Target!=g)return;
        var gate=new Button.ButtonClickedEvent();
        gate.AddListener((UnityEngine.Events.UnityAction)(Action)(()=>ClockPressed(g,button,original)));
        Cancel();
        button.onClick=gate;
        clockOwner=g;clockButton=button;originalTurn=original;turnGate=gate;
        ignoreClockUntil=0;
        Steward.Self.Log.LogInfo("Turn button bound, original callbacks: "+count);
    }
    [HideFromIl2Cpp]
    void ClockPressed(G g,Button button,Button.ButtonClickedEvent original){
        if(button!=clockButton||Time.unscaledTime<ignoreClockUntil||!ClockReady(g))return;
        if(!failed&&root&&!Check(g))return;
        FireClock(original);
    }
    [HideFromIl2Cpp]
    void FireClock(Button.ButtonClickedEvent original){
        ignoreClockUntil=Time.unscaledTime+.8f;
        original.Invoke();
    }
    [HideFromIl2Cpp]
    bool SameTurn(G g){
        var p=Common.Player;
        return g&&g==pending&&g==clockOwner&&p!=null&&p.Pointer==pendingPlayer&&p.round==round;
    }
    [HideFromIl2Cpp]
    void Continue(){
        var g=G.Inst;
        bool valid=modal&&modal.activeSelf&&retryUntil==0&&SameTurn(g)&&ClockReady(g)&&!TurnBlocked(g);
        Cancel();
        if(valid)FireClock(originalTurn);
    }
    [HideFromIl2Cpp]
    void Notify(string msg){actionText.text=msg;until=Time.unscaledTime+2;refresh=0;}
    public void Update(){
        // Key presses last one frame. Do not gate them on the ledger refresh timer.
        if(watchingSettings)TickSettingsInput();
        float now=Time.unscaledTime;
        if(failed)return;
        try{
            if(retryUntil>0&&!CanRetry(G.Inst))Cancel();
            if(now<refresh&&(!running||now<delay)&&(!homePending||now<homeCheck))return;
            bool repaint=now>=refresh;
            if(repaint)refresh=now+((running||homePending) ? .28f : .45f);
            if(!root)Build();
            if(!root)return;
            var g=G.Inst;
            if(!g||!g.isActiveAndEnabled||g.GameOver||Common.Player==null){
                running=homePending=false;homePool=null;menu.SetActive(false);options.SetActive(false);roster.SetActive(false);box.SetActive(false);Cancel();return;
            }
            if(modal.activeSelf&&!SameTurn(g))Cancel();
            if(repaint)ObserveSettlement(g,now);
            if(repaint)BindClock(g);
            if(homePending&&now>=homeCheck)TickHome(g);
            TickSweep(g);
            if(!homePending&&!running)homePool=null;
            if(!repaint&&now<refresh)return;
            if(g.riteSettling||(g.riteResultPanel&&g.riteResultPanel.isActiveAndEnabled)){
                box.SetActive(false);return;
            }
            var rows=Read(Common.Player);
            bool open=g.HasRitePanelShow()&&g.ritePanel.Current!=null;
            box.SetActive(rows.Count>0||open||running||now<summaryUntil||g.HasSudanCard()||HasSuspicion(Common.Player));
            if(sudanMessageUntil>0&&now>=sudanMessageUntil&&advancedMenu.activeInHierarchy)
                ResetSudanCaption();
            int count=rows.Count(x=>!x.done);
            MatchHud(g);
            remaining.text=count+" 待办";
            foldStroke.SetActive(folded);
            int pages=Math.Max(1,(rows.Count+PageSize-1)/PageSize);
            page%=pages;
            var visible=rows.OrderBy(a=>a.done).Skip(page*PageSize).Take(PageSize).ToList();
            for(int i=0;i<PageSize;i++){
                bool show=!folded&&i<visible.Count;
                if(notices[i].activeSelf!=show)notices[i].SetActive(show);
                if(!show)continue;
                var entry=visible[i];
                states[i].text=entry.done?"已排":"待办";
                states[i].color=entry.done?new Color(.58f,.77f,.66f):gold;
                subjects[i].text=entry.name;
                subjects[i].color=entry.done?new Color(.8f,.78f,.68f):ivory;
                peopleCounts[i].text=entry.staff;
                peopleCounts[i].color=entry.done?new Color(.74f,.74f,.61f):gold;
            }
            float bottom=folded?48:52+visible.Count*RowHeight;
            pager.SetActive(!folded&&pages>1);
            if(!folded&&pages>1){
                pageText.text="下一页    "+(page+1)+" / "+pages;
                pager.GetComponent<RectTransform>().anchoredPosition=new Vector2(12,-bottom);
                bottom+=36;
            }
            fill.SetActive(open&&!running);
            pin.SetActive(open&&!running);
            dress.SetActive(open&&!running);
            if(open)pinText.text=Tracked(g.ritePanel.Current.id)?"取消提醒":"加入提醒";
            if(open&&!running)DrawDress(g.ritePanel,now);
            pin.GetComponent<RectTransform>().anchoredPosition=new Vector2(140,-bottom);
            dress.GetComponent<RectTransform>().anchoredPosition=new Vector2(12,-bottom-45);
            fill.GetComponent<RectTransform>().anchoredPosition=new Vector2(12,-bottom);
            sweepBar.SetActive(!open||running);
            sweepBar.GetComponent<RectTransform>().anchoredPosition=new Vector2(12,-bottom);
            float foot=bottom+(open&&!running?96:52);
            ledgerRect.sizeDelta=new Vector2(PanelWidth,foot);
            PlaceLedger();
            sweepText.text=running?"停止  "+cursor+"/"+queue.Count:Time.unscaledTime<summaryUntil?summary:"一键清扫";
            unloadButton.interactable=!running&&!homePending&&now>=unloadCooldown;
            if(now>=unloadUntil)unloadText.text="一键卸装";
            if(Time.unscaledTime>until)actionText.text="一键上人";
        }catch(Exception e){
            running=homePending=false;homePool=null;
            Steward.Self.Log.LogError(e);
            if(!root||!modal||!ready){failed=true;if(root)root.SetActive(false);}
            else {
                menu.SetActive(false);
                // The ledger can fail on the same data as Missing. Preserve the independent retry.
                if(retryUntil<=0)Cancel();
                box.SetActive(false);refresh=Time.unscaledTime+3;
            }
        }
    }

    // Preserve a maximum matching for remaining required slots before choosing by score.
    [HideFromIl2Cpp]
    static int Capacity(List<List<int>> rows,HashSet<int> used){
        var owner=new Dictionary<int,int>();
        bool Match(int i,HashSet<int> seen){
            foreach(int id in rows[i]){
                if(used.Contains(id)||!seen.Add(id))continue;
                if(!owner.TryGetValue(id,out int old)||Match(old,seen)){owner[id]=i;return true;}
            }
            return false;
        }
        for(int i=0;i<rows.Count;i++)Match(i,new HashSet<int>());
        return owner.Count;
    }
    [HideFromIl2Cpp]
    static int NetSupport(Card c)=>CardExtensions.GetTag(c,"support",false)-CardExtensions.GetTag(c,"oppose",false);
    int watchedUid=-1;
    float reportAt;
    bool diagnosticsUnavailable;
    [HideFromIl2Cpp]
    void ObserveSettlement(G g,float now){
        if(diagnosticsUnavailable)return;
        try{
            var panel=g.riteResultPanel;
            if(!g.riteSettling||!panel||panel.rite==null){
                if(watchedUid!=-1)Steward.Self.Log.LogInfo("Settlement ended");
                watchedUid=-1;return;
            }
            var current=panel.rite;
            if(watchedUid!=current.uid){
                watchedUid=current.uid;reportAt=now+18;
                Steward.Self.Log.LogInfo($"Settlement {current.id}, fast={FastEnabled(current.id)}");
            }else if(now>=reportAt){
                reportAt=float.PositiveInfinity;
                Steward.Self.Log.LogInfo($"Settlement still open {current.id}, active={panel.isActiveAndEnabled}, hidden={panel.noShow}, final={panel.finalPromise!=null}, text={panel.textResultShowPromise!=null}, waiting={panel.showWaiting}, dice={panel.waitingDice}, parts={panel.settlements?.Count}, advances={resultSteps}");
            }
        }catch(Exception){diagnosticsUnavailable=true;}
    }
    [HideFromIl2Cpp]
    static int Goal(int task)=>task switch {
        5000001 or 5001501=>10,5002006=>8,5002036 or 5002037=>12,5002038=>14,_=>0
    };
    [HideFromIl2Cpp]
    static string[] HintStats(Rite rite){
        // Use the actual roll for known daily jobs, even with a translated or missing hint.
        switch(rite.id){
            case 5000001:case 5002006:return new[]{"wisdom","social"};
            case 5001501:case 5002037:return new[]{"charm","social"};
            case 5002036:return new[]{"wisdom","survival"};
            case 5002038:return new[]{"battle","physique"};
        }
        var tags=new HashSet<string>();
        var tips=rite.data?.tag_tips_up?.tips;
        if(tips!=null)for(int t=0;t<tips.Length;t++){
            var code=StatCode(tips[t]);
            if(code!=null)tags.Add(code);
        }
        return tags.ToArray();
    }
    [HideFromIl2Cpp]
    static int SumStats(Card c,string[] tags)=>tags.Sum(t=>CardExtensions.GetTag(c,t,false));
    [HideFromIl2Cpp]
    static int HouseScore(Card c)=>c==null?0:CardExtensions.GetTag(c,"wisdom",false)+CardExtensions.GetTag(c,"social",false);
    // Manual selection ranks the strongest legal cards first, including reserved people.
    // The panel's own validator decides eligibility. Key is 1-based like the rite file.
    [HideFromIl2Cpp]
    internal static Func<Card,int> SlotScore(Rite rite,int key){
        if(rite==null||key<1)return null;
        if(rite.id==5001001&&key==5)return NetSupport;
        if(!RoleStats(rite.id).TryGetValue(key,out var tags)){
            var slots=rite.data?.cards_slot;
            string k="s"+key;
            if(slots!=null&&slots.ContainsKey(k)){
                string hint=slots[k]?.text??"";
                tags=Regex.Matches(hint,"智慧|社交|魅力|战斗|体魄|魔力|生存|隐匿")
                    .Cast<Match>().Select(m=>StatCode(m.Value)).Distinct().ToArray();
            }
            if(tags==null||tags.Length==0)tags=HintStats(rite);
        }
        return tags.Length==0?null:c=>SumStats(c,tags);
    }
    [HideFromIl2Cpp]
    static List<Card> RankPeople(Rite rite,IEnumerable<Card> hand){
        var eligible=hand.Where(c=>c!=null&&CardExtensions.IsChar(c)&&
            !(rite.id==5000133&&c.id==2000461)&&!Excluded(c)&&
            !(rite.id==5001001&&CardExtensions.GetTag(c,"lock_148",false)>0));
        int Total(Card c)=>stats.Sum(t=>CardExtensions.GetTag(c,t,false));
        if(rite.id==5001001){
            int margin=0;
            var cards=rite.cards;
            // s5 is the delegate. All other seated cards already contribute.
            for(int i=0;cards!=null&&i<cards.Count;i++)
                if(i!=4&&cards[i]!=null)margin+=NetSupport(cards[i]);
            return eligible.Select(c=>(c,net:NetSupport(c),cost:Total(c)))
                .OrderByDescending(x=>margin+x.net>0)
                .ThenByDescending(x=>margin+x.net>0?0:x.net)
                .ThenBy(x=>x.cost).ThenBy(x=>x.c.uid).Select(x=>x.c).ToList();
        }
        var tags=HintStats(rite);
        if(rite.id==5000133||tags.Length==0)return eligible.OrderBy(Total).ThenBy(c=>c.uid).ToList();
        int goal=Goal(rite.id);
        return eligible.Select(c=>(c,score:SumStats(c,tags),cost:Total(c)))
            .OrderByDescending(x=>goal>0?Math.Min(goal,x.score):x.score)
            .ThenBy(x=>x.cost).ThenBy(x=>x.score).ThenBy(x=>x.c.uid).Select(x=>x.c).ToList();
    }
    // Optimize both optional household seats together. A helper can work alone.
    // Fixed occupants count toward the goal and are never removed or moved.
    [HideFromIl2Cpp]
    static (int seat,Card person) NextHouse(List<Card> pool,Card left,Card right,
        Func<Card,bool> fitsLeft,Func<Card,bool> fitsRight){
        int goal=Goal(5000001),fixedScore=HouseScore(left)+HouseScore(right);
        if(fixedScore>=goal||(left!=null&&right!=null))return (0,null);
        var people=pool.Where(c=>c.uid!=left?.uid&&c.uid!=right?.uid)
            .Select(c=>(c,l:left==null&&fitsLeft(c),r:right==null&&fitsRight(c)))
            .Where(x=>x.l||x.r).Select(x=>{
                int score=HouseScore(x.c),cost=score;
                foreach(var t in stats)if(t!="wisdom"&&t!="social")cost+=CardExtensions.GetTag(x.c,t,false);
                return (x.c,score,cost,x.l,x.r);
            }).ToArray();
        (int seat,Card person) best=(0,null);
        (int,int,int,int,int,int) bestKey=default;
        void Try(int seat,Card first,Card second,int score,int cost){
            if((left!=null||right!=null)&&score<=0)return;
            var key=(-Math.Min(goal,fixedScore+score),second==null?1:2,cost,score,first.uid,second?.uid??0);
            if(best.person!=null&&key.CompareTo(bestKey)>=0)return;
            bestKey=key;best=(seat,first);
        }
        foreach(var x in people){
            if(x.l||x.r)Try(x.l?1:2,x.c,null,x.score,x.cost);
        }
        if(left==null&&right==null&&(best.person==null||HouseScore(best.person)<goal)){
            foreach(var x in people)if(x.l)
                foreach(var y in people)if(y.r&&x.c.uid!=y.c.uid)
                    Try(1,x.c,y.c,x.score+y.score,x.cost+y.cost);
        }
        return best;
    }
    // Extract positive, explicitly numbered dice terms from the same rite files
    // that supply the slot definitions. A repeated result threshold isn't another test.
    static readonly Dictionary<int,Dictionary<int,string[]>> roleCache=new();
    [HideFromIl2Cpp]
    static Dictionary<int,string[]> RoleStats(int id){
        if(roleCache.TryGetValue(id,out var cached))return cached;
        var roles=new Dictionary<int,string[]>();
        roleCache[id]=roles;
        if(id==5006685){
            roles[1]=roles[2]=new[]{"wisdom","physique"};
            roles[4]=new[]{"social","conceal"};
            return roles;
        }
        if(id==5001001||id==5000133||Goal(id)>0)return roles;
        try{
            var path=System.IO.Path.Combine(BepInEx.Paths.GameRootPath,"Sultan's Game_Data","StreamingAssets","config","rite",id+".json");
            if(!System.IO.File.Exists(path))return roles;
            string text=Regex.Replace(System.IO.File.ReadAllText(path),@"//[^\r\n]*","");
            var terms=new Dictionary<int,HashSet<string>>();
            foreach(Match roll in Regex.Matches(text,@"""r\d+:([^""\r\n]+)""\s*:")){
                string expr=Regex.Replace(roll.Groups[1].Value,@"\s+","");
                foreach(Match m in Regex.Matches(expr,@"(?:^|\+)s(\d+)\.([\u4e00-\u9fff]+)(?=$|[-+<>=])")){
                    string stat=StatCode(m.Groups[2].Value);
                    if(stat==null||!int.TryParse(m.Groups[1].Value,out int pos))continue;
                    if(!terms.TryGetValue(pos,out var tags))terms[pos]=tags=new HashSet<string>();
                    tags.Add(stat);
                }
            }
            foreach(var x in terms)roles[x.Key]=x.Value.ToArray();
        }catch(Exception e){Steward.Self.Log.LogWarning("Using task hints for "+id+": "+e.Message);}
        return roles;
    }
    // Minimum-cost assignment with a spare column per seat for unmatched roles.
    // Rows are in UI order, columns in stable card order. No factorial search.
    [HideFromIl2Cpp]
    static int[] BestColumns(long[,] cost){
        int n=cost.GetLength(0),m=cost.GetLength(1);
        var u=new long[n+1];var v=new long[m+1];
        var owner=new int[m+1];var parent=new int[m+1];
        for(int i=1;i<=n;i++){
            owner[0]=i;int j=0;
            var seen=new bool[m+1];
            var dist=Enumerable.Repeat(long.MaxValue/4,m+1).ToArray();
            do{
                seen[j]=true;int row=owner[j],next=0;long step=long.MaxValue/4;
                for(int k=1;k<=m;k++)if(!seen[k]){
                    long c=cost[row-1,k-1]-u[row]-v[k];
                    if(c<dist[k]){dist[k]=c;parent[k]=j;}
                    if(dist[k]<step){step=dist[k];next=k;}
                }
                for(int k=0;k<=m;k++){
                    if(seen[k]){u[owner[k]]+=step;v[k]-=step;}
                    else dist[k]-=step;
                }
                j=next;
            }while(owner[j]!=0);
            do{int k=parent[j];owner[j]=owner[k];j=k;}while(j!=0);
        }
        var chosen=new int[n];
        for(int j=1;j<=m;j++)if(owner[j]>0)chosen[owner[j]-1]=j-1;
        return chosen;
    }
    [HideFromIl2Cpp]
    static Dictionary<int,int> PlanRoles(int task,List<int> keys,List<Card> pool,
        Dictionary<int,List<int>> choices,Func<int,bool> required,Func<int,Card> seated){
        var roles=RoleStats(task);
        if(!keys.Any(roles.ContainsKey))return null;
        bool mint=task==5006685;
        int n=keys.Count,m=pool.Count;
        var cost=new long[n,m+n];
        var values=new Dictionary<(int,string),int>();
        int Stat(Card c,string t){
            if(!values.TryGetValue((c.uid,t),out int x))
                values[(c.uid,t)]=x=CardExtensions.GetTag(c,t,false);
            return x;
        }
        for(int i=0;i<n;i++){
            int k=keys[i];var legal=new HashSet<int>(choices[k]);
            bool specific=roles.TryGetValue(k,out var tags);
            long benefit=100000000000L+(required(k)?10000000000000L:0L);
            // When only two people are free, keep the artisan and the cover-up.
            if(mint&&k==4)benefit+=1000000000000L;
            for(int j=0;j<m;j++){
                var c=pool[j];
                if(!legal.Contains(c.uid)){cost[i,j]=1;continue;}
                int total=stats.Sum(t=>Stat(c,t));
                long score=specific?tags.Sum(t=>Stat(c,t)):0;
                // In mixed checks unknown seats keep the original hint ranking.
                long merit=specific?score*(mint&&k==4?100000000L:10000L)-total:-j;
                cost[i,j]=-benefit-merit;
            }
        }
        var picked=BestColumns(cost);
        var plan=new Dictionary<int,int>();
        for(int i=0;i<n;i++)if(picked[i]<m)plan[keys[i]]=pool[picked[i]].uid;
        if(!mint)return plan;
        // The guaranteed 20-coin pair only replaces production seats when it
        // doesn't weaken the best available cover-up or move a hand-placed card.
        Card Pick(int k)=>plan.TryGetValue(k,out int uid)?pool.First(c=>c.uid==uid):seated(k);
        int Cover(Card c)=>c==null?0:Stat(c,"social")+Stat(c,"conceal");
        var guard=Pick(4);
        if(guard==null)return plan;
        Card For(int k,int id)=>seated(k) is Card fixedCard?(fixedCard.id==id?fixedCard:null):
            choices.TryGetValue(k,out var legal)?pool.FirstOrDefault(c=>c.id==id&&legal.Contains(c.uid)):null;
        foreach(int first in new[]{2000352,2000005}){
            var a=For(1,first);var b=For(2,first==2000352?2000005:2000352);
            if(a==null||b==null)continue;
            var cover=guard;
            if(cover.uid==a.uid||cover.uid==b.uid){
                if(!choices.TryGetValue(4,out var legal))continue;
                cover=pool.FirstOrDefault(c=>c.uid!=a.uid&&c.uid!=b.uid&&legal.Contains(c.uid)&&Cover(c)>=Cover(guard));
                if(cover==null)continue;
            }
            if(choices.ContainsKey(1))plan[1]=a.uid;
            if(choices.ContainsKey(2))plan[2]=b.uid;
            if(choices.ContainsKey(4))plan[4]=cover.uid;
            break;
        }
        return plan;
    }
    // The bath checks the card already seated in s2 when qualifying non-nobles.
    static int PassId(int task)=>task switch {5001501=>2000524,5002006=>2000525,_=>0};
    static string PassName(int task)=>task==5001501?"洗浴金卡":"借书证";
    enum PassState { Wait, Seated, Absent, Blocked, Occupied, NoStaff }
    int passUid=-1,visitGoldUid=-1;
    bool allowVisitGold;
    Text visitPolicy;
    static string VisitPath=>System.IO.Path.Combine(BepInEx.Paths.ConfigPath,"DailySteward.visitGold.txt");
    static string PassPath=>System.IO.Path.Combine(BepInEx.Paths.ConfigPath,"DailySteward.disabledPasses.txt");
    HashSet<int> disabledPasses=new();
    [HideFromIl2Cpp]
    bool UsePass(int task)=>PassId(task)!=0&&!disabledPasses.Contains(PassId(task));
    [HideFromIl2Cpp]
    void LoadPassSettings(){
        if(!System.IO.File.Exists(PassPath))return;
        disabledPasses=new HashSet<int>(System.IO.File.ReadAllLines(PassPath).Select(int.Parse));
    }
    [HideFromIl2Cpp]
    void TogglePass(int task){
        int id=PassId(task);
        if(id==0)return;
        var next=new HashSet<int>(disabledPasses);
        if(!next.Add(id))next.Remove(id);
        System.IO.File.WriteAllLines(PassPath,next.OrderBy(x=>x).Select(x=>x.ToString()));
        disabledPasses=next;
    }
    [HideFromIl2Cpp]
    PassState PreparePass(G g,P panel,Rite rite,bool sweep){
        if(panel.slotPopsRunning||panel.Slots==null)return PassState.Wait;
        int id=PassId(rite.id),pos=prices[rite.id].slot;
        S payment=null,person=null;
        var slots=panel.Slots;
        for(int i=0;i<slots.Count;i++){
            var s=slots[i];
            if(!s||s.Slot==null)continue;
            if(s.Index+1==pos)payment=s;
            if(s.Index==0)person=s;
        }
        if(!payment||!person||!payment.gameObject.activeInHierarchy)return PassState.Wait;
        if(payment.Slot.is_enemy||payment.Slot.open_adsorb)return PassState.Blocked;
        var stored=At(rite,pos);
        if(payment.Current!=null&&stored!=null&&payment.Current.uid!=stored.uid)return PassState.Blocked;
        var current=payment.Current??stored;
        if(current!=null){
            if(current.id!=id)return PassState.Occupied;
            if(sweep&&!UsePass(rite.id))return PassState.Occupied;
            if(passUid>=0&&passUid!=current.uid)return PassState.Blocked;
            passUid=current.uid;
            return PassState.Seated;
        }
        if(passUid>=0)return PassState.Blocked; // never retry with gold after a pass was removed
        if(!UsePass(rite.id))return PassState.Absent;
        var cards=Common.Player.cards;
        Card pass=null;
        bool known=false,staff=person.Current!=null||At(rite,1)!=null;
        for(int i=0,n=cards.Count;i<n;i++){
            var c=cards[i];if(c==null)continue;
            if(c.id==id){
                known=true;
                if(CardExtensions.IsHandCard(c))pass=c;
            }else if(!staff&&CardExtensions.IsHandCard(c)&&CardExtensions.IsChar(c)&&!Excluded(c)){
                staff=true;
            }
        }
        if(pass==null){
            if(known)return PassState.Blocked;
            if(sweep&&allowVisitGold){
                var rites=Common.Player.rites;
                for(int i=0;i<rites.Count;i++){
                    var r=rites[i];if(r==null||r.IsCleaned||r.cards==null)continue;
                    var used=r.cards;
                    for(int j=0;j<used.Count;j++)if(used[j]?.id==id)return PassState.Blocked;
                }
            }
            return PassState.Absent;
        }
        if(!staff)return PassState.NoStaff;
        if(!payment.IsCardSatisified(pass))return PassState.Blocked;
        if(!Ready(g,pass))return PassState.Wait;
        var cc=CC.SafeGetController(pass);
        if(!cc||cc.slot!=null||cc.card?.uid!=pass.uid||panel.Current?.Pointer!=rite.Pointer||
           payment.Current!=null||At(rite,pos)!=null)return PassState.Blocked;
        passUid=pass.uid;
        payment.DropCard(cc);
        return payment.Current?.uid==passUid?PassState.Wait:PassState.Blocked;
    }
    // Only the first seat takes a character at the bath and bookstore.
    bool homePending;
    float homeCheck,homeTimeout;
    int homeDay,homePlaced;
    IntPtr homeOwner,homeRite;
    List<Card> homePool;
    enum HomeState { Wait,Placed,Done,Unavailable,Changed }
    [HideFromIl2Cpp]
    HomeState HomeStep(G g,P panel,Rite rite){
        if(panel.slotPopsRunning||panel.Slots==null)return HomeState.Wait;
        bool single=PassId(rite.id)!=0;
        S noble=null,helper=null;
        var slots=panel.Slots;
        for(int i=0;i<slots.Count;i++){
            var s=slots[i];
            if(!s||s.Slot==null)continue;
            if(s.Index==0)noble=s;
            if(s.Index==1)helper=s;
        }
        if(!noble||(!single&&!helper))return HomeState.Wait;
        bool Empty(S slot)=>slot.Current==null&&At(rite,slot.Index+1)==null;
        if(!Empty(noble)&&(single||!Empty(helper)))return HomeState.Done;
        var left=noble.Current??At(rite,1);
        var right=single?null:(helper.Current??At(rite,2));
        if(!single&&HouseScore(left)+HouseScore(right)>=Goal(5000001))return HomeState.Done;
        if(homePool==null){
            var hand=new List<Card>();
            var cards=Common.Player.cards;
            for(int i=0,n=cards.Count;i<n;i++){
                var c=cards[i];
                if(c!=null&&CardExtensions.IsHandCard(c))hand.Add(c);
            }
            // NextHouse already ranks both seats. Do not score the whole hand twice.
            homePool=single?RankPeople(rite,hand):hand.Where(c=>CardExtensions.IsChar(c)&&!Excluded(c)).ToList();
        }
        foreach(var s in single?new[]{noble}:new[]{noble,helper}){
            if(!Empty(s))continue;
            if(!s.gameObject.activeInHierarchy)return HomeState.Wait;
            if(s.Slot.is_enemy||s.Slot.open_adsorb)return HomeState.Changed;
        }
        bool Free(Card c){
            if(c==null||c.uid==left?.uid||c.uid==right?.uid||!CardExtensions.IsHandCard(c))return false;
            var controller=c.gameObject?CC.SafeGetController(c):null;
            return !controller||controller.slot==null;
        }
        S slot=noble;
        Card pick;
        if(single)pick=homePool.FirstOrDefault(c=>Free(c)&&noble.IsCardSatisified(c));
        else{
            var next=NextHouse(homePool.Where(Free).ToList(),left,right,
                c=>noble.IsCardSatisified(c),c=>helper.IsCardSatisified(c));
            slot=next.seat==2?helper:noble;
            pick=next.person;
        }
        if(pick==null)return HomeState.Unavailable;
        if(!Ready(g,pick))return HomeState.Wait;
        var cc=CC.SafeGetController(pick);
        if(!cc||cc.slot!=null||!Empty(slot)||panel.Current?.Pointer!=rite.Pointer||
           !slot.IsCardSatisified(pick))return HomeState.Changed;
        int uid=pick.uid;
        slot.DropCard(cc);
        homePool.Remove(pick);
        if(slot.Current?.uid!=uid)return HomeState.Changed;
        if(!single)Steward.Self.Log.LogInfo($"Household s{slot.Index+1} card={pick.id} score={HouseScore(pick)}");
        return HomeState.Placed;
    }
    [HideFromIl2Cpp]
    void TickHome(G g){
        float now=Time.unscaledTime;
        homeCheck=now+StepInterval;
        var p=Common.Player;
        if(p.Pointer!=homeOwner||p.round!=homeDay||!g.HasRitePanelShow()||
           g.ritePanel.Current?.Pointer!=homeRite||Busy(g)){
            homePending=false;until=0;refresh=0;return;
        }
        if(now>homeTimeout){homePending=false;Notify("请检查空位");return;}
        var panel=g.ritePanel;
        int id=panel.Current.id;
        if(PassId(id)!=0){
            var pass=PreparePass(g,panel,panel.Current,false);
            if(pass==PassState.Wait)return;
            if(pass==PassState.Blocked||pass==PassState.NoStaff){
                homePending=false;Notify(pass==PassState.NoStaff?"没有可安排的人选":"请检查"+PassName(id));return;
            }
            var result=HomeStep(g,panel,panel.Current);
            if(result==HomeState.Wait)return;
            homePending=false;
            if(result==HomeState.Placed||result==HomeState.Done)
                Notify(pass==PassState.Seated?"已放"+PassName(id)+"和人物":pass==PassState.Occupied?"已保留手动付款":"已上人，未放金币");
            else Notify("请检查人选");
            return;
        }
        var state=HomeStep(g,panel,panel.Current);
        if(state==HomeState.Wait)return;
        if(state==HomeState.Placed){homePlaced++;if(homePlaced<2)return;}
        homePending=false;
        if(state==HomeState.Changed){Notify("请检查人选");return;}
        Notify(homePlaced>0?"已安排 "+homePlaced+" 人":state==HomeState.Done?"家业已安排":"没有可安排的人选");
    }
    [HideFromIl2Cpp]
    void Assign(){
        var g=G.Inst;
        if(!g||!g.HasRitePanelShow()||g.CurrentDrag!=null||modal.activeSelf||running||homePending)return;
        var panel=g.ritePanel;var rite=panel.Current;
        if(rite==null||rite.data==null)return;
        if(rite.start&&!rite.data.auto_begin){Notify("任务已开始");return;}
        if(rite.id==5000001||PassId(rite.id)!=0){
            var p=Common.Player;
            passUid=-1;
            homeOwner=p.Pointer;homeDay=p.round;homeRite=rite.Pointer;homePlaced=0;
            homePool=null;homePending=true;homeTimeout=Time.unscaledTime+6;
            Notify("正在安排…");
            TickHome(g);return;
        }
        if(panel.slotPopsRunning){Notify("请等提示结束");return;}
        var slots=new List<S>();
        for(int i=0;i<panel.Slots.Count;i++){
            var s=panel.Slots[i];
            if(!s||s.Current!=null||At(rite,s.Index+1)!=null||s.Slot==null||s.Slot.is_enemy||s.Slot.open_adsorb||!s.gameObject.activeInHierarchy)continue;
            if(rite.id==5001001&&s.Index!=4||rite.id==5000133&&s.Index!=1)continue;
            slots.Add(s);
        }
        if(slots.Count==0){Notify("没有空位");return;}
        var pool=new Dictionary<int,Card>();
        var cards=Common.Player.cards;
        for(int i=0,n=cards.Count;i<n;i++){
            var c=cards[i];
            if(c==null||!c.gameObject||!CardExtensions.IsHandCard(c)||!CardExtensions.IsChar(c))continue;
            var cc=CC.SafeGetController(c);if(!cc||cc.slot!=null)continue;
            pool[c.uid]=c;
        }
        var order=slots.OrderBy(s=>s.transform.position.x).ThenBy(s=>s.Index).ToList();
        var ranked=RankPeople(rite,pool.Values);
        var roles=RoleStats(rite.id);
        if(order.Any(s=>roles.ContainsKey(s.Index+1))){
            var slotsByKey=order.ToDictionary(s=>s.Index+1);
            var legal=order.ToDictionary(s=>s.Index+1,s=>ranked.Where(c=>s.IsCardSatisified(c)).Select(c=>c.uid).ToList());
            var plan=PlanRoles(rite.id,order.Select(s=>s.Index+1).ToList(),ranked,legal,
                k=>!slotsByKey[k].Slot.is_empty||slotsByKey[k].Slot.is_key!=0,k=>At(rite,k));
            int assigned=0;
            foreach(var slot in order){
                if(panel.Current?.uid!=rite.uid||panel.slotPopsRunning)break;
                if(!slot||slot.Current!=null||!slot.gameObject.activeInHierarchy||
                   !plan.TryGetValue(slot.Index+1,out int uid))continue;
                var person=pool[uid];var ctl=CC.SafeGetController(person);
                if(!ctl||ctl.slot!=null||!CardExtensions.IsHandCard(person)||!slot.IsCardSatisified(person))continue;
                slot.DropCard(ctl);
                if(slot.Current?.uid==uid)assigned++;
            }
            Notify(assigned>0?"已安排 "+assigned+" 人":"没有可安排的人选");
            return;
        }
        // Only future required seats need a full candidate list for matching.
        var choices=new List<int>[order.Count];
        var used=new HashSet<int>();int placed=0;
        for(int i=0;i<order.Count;i++){
            var s=order[i];
            if(!s||s.Current!=null||!s.gameObject.activeInHierarchy)continue;
            if(panel.Current?.uid!=rite.uid||panel.slotPopsRunning)break;
            var required=new List<List<int>>();
            for(int j=i+1;j<order.Count;j++){
                var later=order[j];
                if(!later||later.Current!=null||later.Slot==null||later.Slot.is_empty&&later.Slot.is_key==0)continue;
                required.Add(choices[j]??=ranked.Where(c=>later.IsCardSatisified(c)).Select(c=>c.uid).ToList());
            }
            int target=Capacity(required,used);
            bool must=!s.Slot.is_empty||s.Slot.is_key!=0;
            int best=-1,max=-1;
            foreach(var candidate in ranked){
                int id=candidate.uid;
                if(used.Contains(id)||!s.IsCardSatisified(candidate))continue;
                used.Add(id);int n=Capacity(required,used);used.Remove(id);
                if(n>max){best=id;max=n;}if(n==target)break;
            }
            if(best<0||(!must&&max<target))continue;
            var c=pool[best];var cc=CC.SafeGetController(c);
            if(!cc||cc.slot!=null||!CardExtensions.IsHandCard(c))continue;
            s.DropCard(cc);
            if(s.Current?.uid==best){placed++;used.Add(best);}
        }
        Notify(placed>0?"已安排 "+placed+" 人":"没有可安排的人选");
    }
}
public partial class Board {
    const int Hero=0;
    static readonly HashSet<int> excluded=new(){Hero};
    static string ExclusionPath=>System.IO.Path.Combine(BepInEx.Paths.ConfigPath,"DailySteward.exclude.txt");
    GameObject roster,menu;
    Text rosterTitle,exclusionCaption;
    readonly List<(int key,string name)> members=new();
    readonly Text[] personRows=new Text[12];
    readonly GameObject[] personButtons=new GameObject[12];
    int rosterPage;
    [HideFromIl2Cpp]
    static int PersonKey(Card c)=>c.id is 2000001 or 2000002 or 2000003 or 2000861 ||
        CardExtensions.GetTag(c,"player",false)>0 ? Hero:c.id;
    [HideFromIl2Cpp]
    static bool Excluded(Card c)=>excluded.Contains(PersonKey(c));
    GameObject mainMenu,passMenu,dailyMenu,advancedMenu,grantMenu;
    static readonly string[] sudanKinds={"杀戮","纵欲","奢靡","征服"};
    static readonly string[] sudanGrades={"石质","青铜","白银","黄金"};
    readonly Text[] grantChoices=new Text[8];
    Text grantAction,grantStatus;
    Button grantButton;
    int grantKind=-1,grantGrade=-1,grantRound;
    IntPtr grantOwner;
    float nextGrant;
    Text bathSwitch,bookSwitch,goldSwitch;
    readonly Text[] rosterNames=new Text[12];
    [HideFromIl2Cpp]
    void DrawPassSettings(){
        void Draw(Text label,int task){
            bool enabled=UsePass(task);
            label.text=enabled?"自动使用":"已关闭";
            SetChoice(label,enabled);
        }
        Draw(bathSwitch,5001501);Draw(bookSwitch,5002006);
        goldSwitch.text=allowVisitGold?"付 1 金":"跳过";
        SetChoice(goldSwitch,allowVisitGold);
    }
    [HideFromIl2Cpp]
    void ToggleVisitGold(){
        System.IO.File.WriteAllText(VisitPath,allowVisitGold?"0":"1");
        allowVisitGold=!allowVisitGold;
    }
    [HideFromIl2Cpp]
    static bool HasSuspicion(Player p){
        var hand=p.cards;
        for(int i=0;hand!=null&&i<hand.Count;i++){
            var c=hand[i];
            if(c!=null&&c.id==2000680&&CardExtensions.IsHandCard(c))return true;
        }
        return false;
    }
    [HideFromIl2Cpp]
    static int SudanDays(Player p)=>Math.Min(7,p.sudan_card_init_life);
    [HideFromIl2Cpp]
    void ResetSudanCaption(){
        sudanMessageUntil=0;
        int days=SudanDays(Common.Player);
        sudanReset.text=days>0?"手中苏丹卡恢复到 "+days+" 天":"手中苏丹卡无期限";
        bothReset.text=days==7?"猜忌和苏丹卡恢复到 7 天":"恢复猜忌和苏丹卡期限";
    }
    // life counts elapsed days. A negative age is ignored by the game's deadline HUD.
    // Only touch existing cards in the player's hand, never the deck or the rule for future draws.
    [HideFromIl2Cpp]
    static int RefillSudan(Player p,int days,bool includeSuspicion,out int found,out int suspicion){
        found=0;
        suspicion=0;
        var hand=p.cards;
        if(hand==null)return 0;
        var changes=new List<(Card card,int age,int target)>();
        for(int i=0;i<hand.Count;i++){
            var c=hand[i];
            if(c==null||c.data==null)continue;
            // The timed card is 2000680. Never reset the hidden policy tracker (2000672).
            bool doubt=includeSuspicion&&c.id==2000680;
            if(!doubt&&(days<=0||c.data.type!="sudan"))continue;
            if(!CardExtensions.IsHandCard(c))continue;
            var ctl=c.gameObject?CC.SafeGetController(c):null;
            if(ctl&&ctl.slot!=null)continue;
            found++;
            int target=doubt?0:p.sudan_card_init_life-days;
            if(c.life<=target)continue;
            if(doubt)suspicion++;
            changes.Add((c,c.life,target));
        }
        int index=0;
        try{
            for(;index<changes.Count;index++){
                var c=changes[index].card;
                c.life=changes[index].target;
                if(c.life!=changes[index].target)throw new InvalidOperationException("Card age did not update");
            }
        }catch{
            for(int i=index;i>=0;i--){
                var old=changes[i];
                old.card.life=old.age;
            }
            throw;
        }
        return changes.Count;
    }
    [HideFromIl2Cpp]
    void RestoreSudan(bool includeSuspicion=false){
        var g=G.Inst;
        var p=Common.Player;
        if(!g||p==null||!g.isActiveAndEnabled||g.GameOver||!advancedMenu.activeInHierarchy)return;
        ResetSudanCaption();
        var label=includeSuspicion?bothReset:sudanReset;
        sudanMessageUntil=Time.unscaledTime+3;
        if(running||homePending||modal.activeSelf||Time.unscaledTime<ignoreClockUntil||
           (g.NextRoundMask&&g.NextRoundMask.activeInHierarchy)||Busy(g)){
            label.text="请等操作结束后再试";return;
        }
        int days=SudanDays(p);
        if(days<=0&&!includeSuspicion)return;
        try{
            int n=RefillSudan(p,days,includeSuspicion,out int found,out int suspicion);
            if(n==0){
                label.text=found==0?(includeSuspicion?"手中没有对应卡牌":"手中没有苏丹卡"):"已是满期限";return;
            }
            g.RequestSavePlayer();
            label.text=includeSuspicion?"已恢复 猜忌 "+suspicion+" 苏丹卡 "+(n-suspicion):n+" 张已恢复至 "+days+" 天";
            Steward.Self.Log.LogInfo("Refill day="+p.round+" sudan="+(n-suspicion)+" suspicion="+suspicion);
            try{if(n>suspicion)g.UpdateSudanLife();}
            catch(Exception e){Steward.Self.Log.LogWarning("Countdown display: "+e.Message);}
        }catch(Exception e){
            label.text="请检查卡牌倒计时";
            Steward.Self.Log.LogError(e);
        }
    }
    // Standard Sultan cards only. The four story variants use different IDs.
    [HideFromIl2Cpp]
    static int SudanId(int kind,int grade){
        if((uint)kind>=4||(uint)grade>=4)throw new ArgumentOutOfRangeException();
        return 2010001+4*kind+grade;
    }
    [HideFromIl2Cpp]
    static bool InCards(Player p,Card card){
        var hand=p.cards;
        for(int i=hand.Count-1;i>=0;i--)
            if(hand[i]?.Pointer==card.Pointer)return true;
        return false;
    }
    [HideFromIl2Cpp]
    static Card GrantSudan(Player p,int kind,int grade){
        int id=SudanId(kind,grade);
        var node=Common.GetCardNode(id);
        if(node==null||node.type!="sudan"||node.rare!=grade+1)
            throw new InvalidOperationException("Unknown Sultan card "+id);
        var pool=p.sudan_card_pool;
        var history=p.sudan_pool_cards;
        int n=pool.Count,h=history.Count;
        Card card=null;
        try{
            // The game registers a new UID, pool index and entry in the lifetime
            // card list. Take ONLY this new object, even if the deck has twins.
            card=PlayerExtensions.AddSudanCard(p,id);
            if(card==null||card.id!=id||pool.Count!=n+1||pool[n]?.Pointer!=card.Pointer||
               history.Count!=h+1||history[h]!=id)
                throw new InvalidOperationException("Unexpected Sultan deck change");
            pool.RemoveAt(n);
            card.bag=0;
            card.life=node.card_vanishing-p.sudan_card_init_life;
            PlayerExtensions.AddCard(p,card);
            if(!InCards(p,card))throw new InvalidOperationException("Hand rejected Sultan card");
        }catch{
            // A cards-changed listener can throw after insertion. Never remove
            // the history entry of an already committed card or retry its draw.
            if(card==null||!InCards(p,card)){
                if(pool.Count==n+1&&pool[n]?.id==id)pool.RemoveAt(n);
                if(history.Count==h+1&&history[h]==id)history.RemoveAt(h);
                throw;
            }
        }
        return card;
    }
    [HideFromIl2Cpp]
    void DrawGrant(bool clear=false){
        if(clear)grantKind=grantGrade=-1;
        for(int i=0;i<8;i++){
            bool selected=i<4?i==grantKind:i-4==grantGrade;
            var label=grantChoices[i];
            SetChoice(label,selected);
            if(selected)label.color=gold;
        }
        bool chosen=grantKind>=0&&grantGrade>=0;
        grantButton.interactable=chosen;
        grantAction.color=chosen?ivory:new Color(.68f,.67f,.60f);
        grantAction.text=chosen?"添加一张"+sudanGrades[grantGrade]+sudanKinds[grantKind]:
            grantKind<0&&grantGrade<0?"请选择类型和品质":grantKind<0?"请选择类型":"请选择品质";
        grantStatus.text="新卡按本局规则倒计时";
    }
    [HideFromIl2Cpp]
    void GiveSudan(){
        var g=G.Inst;var p=Common.Player;
        float now=Time.unscaledTime;
        if(!grantMenu.activeInHierarchy||grantKind<0||grantGrade<0||now<nextGrant)return;
        if(!g||!g.isActiveAndEnabled||g.GameOver||p==null||p.Pointer!=grantOwner||p.round!=grantRound){
            menu.SetActive(false);return;
        }
        if(p.is_armageddon||p.disable_auto_gen_sudan_card){
            grantStatus.text="当前阶段已停止发牌";return;
        }
        if(running||homePending||modal.activeSelf||now<ignoreClockUntil||
           (g.NextRoundMask&&g.NextRoundMask.activeInHierarchy)||Busy(g)||g.HasRitePanelShow()){
            grantStatus.text="请回到空闲地图再添加";return;
        }
        nextGrant=now+.85f;
        Card card;
        try{card=GrantSudan(p,grantKind,grantGrade);}
        catch(Exception e){
            grantStatus.text="添加失败，请检查手牌";Steward.Self.Log.LogError(e);return;
        }
        string added=sudanGrades[grantGrade]+sudanKinds[grantKind];
        DrawGrant(true);
        grantStatus.text="已添加"+added+" × 1";
        try{
            PlayerExtensions.MarkCardGen(p,card);
            g.PutCardOnTable(card);
            g.UpdateSudanLife();
        }catch(Exception e){
            Steward.Self.Log.LogWarning("Granted card display: "+e);
            grantStatus.text="已添加，请切换背包查看";
        }
        g.NeedUpdateHandCards=true;
        g.RequestSavePlayer();
        refresh=0;
        Steward.Self.Log.LogInfo("Granted Sultan card "+card.id+" uid="+card.uid+" day="+p.round);
    }
    [HideFromIl2Cpp]
    void BuildGrantMenu(){
        grantMenu=Node(menu.transform,"GrantSudan",0,0,336,346);
        PageHeading(grantMenu,336,"添加苏丹卡");
        var t=grantMenu.transform;
        for(int row=0;row<2;row++){
            int y=48+76*row;
            Label(Node(t,"Group",14,y,308,26),row==0?"类型":"品质",16,gold,Anchor.Left);
            for(int col=0;col<4;col++){
                int index=4*row+col;
                var tile=Node(t,"Choice"+index,14+78*col,y+28,74,42);
                grantChoices[index]=LedgerButton(tile,(row==0?sudanKinds:sudanGrades)[col],()=>{
                    if(index<4)grantKind=index;else grantGrade=index-4;
                    DrawGrant();
                },false,18);
            }
        }
        grantStatus=Label(Node(t,"Status",10,201,316,32),"",17,ivory,Anchor.Center);
        grantAction=LedgerButton(Node(t,"Give",48,238,ContentWidth,46),"",GiveSudan,true);
        grantButton=grantAction.transform.parent.GetComponent<Button>();
        grantButton.interactable=false;
        LedgerButton(Node(t,"Back",14,292,150,42),"返回",BackFromSettings,false);
        LedgerButton(Node(t,"Done",172,292,150,42),"完成",()=>menu.SetActive(false),true);
        grantMenu.SetActive(false);
    }
    [HideFromIl2Cpp]
    void BuildSettings(){
        menu=Node(root.transform,"QuickSettings",0,0,0,0);
        var rt=menu.GetComponent<RectTransform>();
        rt.anchorMin=Vector2.zero;rt.anchorMax=Vector2.one;rt.offsetMin=rt.offsetMax=Vector2.zero;
        menu.AddComponent<Image>().color=new Color(0,0,0,.10f);
        menu.AddComponent<Button>().onClick.AddListener((UnityEngine.Events.UnityAction)(Action)(()=>menu.SetActive(false)));
        var pop=mainMenu=Node(menu.transform,"Menu",0,0,PanelWidth,356);
        PageHeading(pop,PanelWidth,"事务设置");
        LedgerButton(Node(pop.transform,"Order",12,52,ContentWidth,44),"清扫顺序",()=>{
            menu.SetActive(false);
            if(running||modal.activeSelf)return;
            settingsPage=0;DrawOrder();options.SetActive(true);
        },true,18);
        exclusionCaption=LedgerButton(Node(pop.transform,"Exclusions",12,101,ContentWidth,44),"排除人物   "+excluded.Count,()=>{
            menu.SetActive(false);OpenRoster();
        },true,18);
        try{LoadPassSettings();}catch(Exception e){Steward.Self.Log.LogWarning(e.Message);}
        LedgerButton(Node(pop.transform,"Passes",12,150,ContentWidth,44),"用卡设置",()=>{
            DrawPassSettings();mainMenu.SetActive(false);passMenu.SetActive(true);
        },true,18);
        LedgerButton(Node(pop.transform,"DailyOptions",12,199,ContentWidth,44),"提醒与剧情",()=>{
            mainMenu.SetActive(false);dailyMenu.SetActive(true);
        },true,18);
        Trim(pop,16,251,PanelWidth-32,1,brass);
        Trim(pop,PanelWidth/2,251,5,5,gold,0,1,true);
        LedgerButton(Node(pop.transform,"ResetPosition",12,260,ContentWidth,38),"恢复面板默认位置",ResetPosition,false,16);
        LedgerButton(Node(pop.transform,"Advanced",12,305,ContentWidth,38),"高级功能",ShowAdvanced,false,16);
        advancedMenu=Node(menu.transform,"AdvancedSettings",0,0,310,302);
        PageHeading(advancedMenu,310,"高级功能");
        var a=advancedMenu.transform;
        Label(Node(a,"Notice",12,46,286,34),"以下操作会直接修改当前存档",16,gold,Anchor.Center);
        sudanReset=LedgerButton(Node(a,"RestoreSudan",12,86,286,43),"手中苏丹卡恢复到 7 天",()=>RestoreSudan(false),false);
        bothReset=LedgerButton(Node(a,"RestoreBoth",12,135,286,43),"猜忌和苏丹卡恢复到 7 天",()=>RestoreSudan(true),false);
        LedgerButton(Node(a,"AddSudan",12,184,286,43),"添加苏丹卡",()=>{
            var p=Common.Player;if(p==null)return;
            grantOwner=p.Pointer;grantRound=p.round;
            DrawGrant(true);advancedMenu.SetActive(false);grantMenu.SetActive(true);
        },false);
        LedgerButton(Node(a,"Back",12,246,138,42),"返回",BackFromSettings,false);
        LedgerButton(Node(a,"Done",160,246,138,42),"完成",()=>menu.SetActive(false),true);
        advancedMenu.SetActive(false);
        BuildGrantMenu();
        dailyMenu=Node(menu.transform,"DailySettings",0,0,350,464);
        PageHeading(dailyMenu,350,"提醒与剧情");
        var d=dailyMenu.transform;
        void Switch(int y,string caption,ConfigEntry<bool> entry){
            Text label=null;
            void Draw(){
                label.text=entry.Value?"开启":"关闭";
                SetChoice(label,entry.Value);
            }
            label=SettingRow(Node(d,entry.Definition.Key,12,y,326,42),caption,()=>{
                entry.Value=!entry.Value;Draw();
            });
            Draw();
        }
        Switch(52,"过回合确认",Steward.confirm);
        Switch(100,"无人可派时免提醒",Steward.filter);
        Switch(148,"浴场快进",Steward.fastBath);
        Switch(196,"治理家业快进",Steward.fastHome);
        Switch(244,"书店、淘书、藏书室快进",Steward.fastBooks);
        // The preloader reads this shared setting before any plugin starts.
        // Keep existing preferences and change only the console, never disk logging.
        if(ConfigFile.CoreConfig.TryGetEntry<bool>("Logging.Console","Enabled",out var console))
            Switch(292,"框架日志窗口（重启生效）",console);
        Label(Node(d,"Note",12,338,326,62),"已排除人物不计入可派人手\n快进不花钱、不重投，特殊剧情手动处理",16,muted,Anchor.Center);
        LedgerButton(Node(d,"Back",12,408,158,44),"返回",BackFromSettings,false);
        LedgerButton(Node(d,"Done",180,408,158,44),"完成",()=>menu.SetActive(false),true);
        dailyMenu.SetActive(false);
        passMenu=Node(menu.transform,"PassSettings",0,0,310,310);
        PageHeading(passMenu,310,"用卡设置");
        var t=passMenu.transform;
        bathSwitch=SettingRow(Node(t,"Bath",12,52,286,42),"洗浴金卡",()=>{TogglePass(5001501);DrawPassSettings();});
        bookSwitch=SettingRow(Node(t,"Books",12,100,286,42),"借书证",()=>{TogglePass(5002006);DrawPassSettings();});
        goldSwitch=SettingRow(Node(t,"Fallback",12,148,286,42),"无卡或关闭用卡时",()=>{ToggleVisitGold();DrawPassSettings();});
        Label(Node(t,"Note",10,194,290,55),"付金币仅限一键清扫\n设置自动保存，所有存档共用",16,muted,Anchor.Center);
        LedgerButton(Node(t,"Back",12,256,138,42),"返回",BackFromSettings,false);
        LedgerButton(Node(t,"Done",160,256,138,42),"完成",()=>menu.SetActive(false),true);
        passMenu.SetActive(false);
        menu.SetActive(false);
    }
    [HideFromIl2Cpp]
    void ShowAdvanced(){
        if(Common.Player==null)return;
        ResetSudanCaption();
        mainMenu.SetActive(false);grantMenu.SetActive(false);advancedMenu.SetActive(true);
    }
    [HideFromIl2Cpp]
    void BackFromSettings(){
        if(modal.activeSelf)return;
        if(options.activeSelf||roster.activeSelf){
            options.SetActive(false);roster.SetActive(false);
        }else if(!menu.activeSelf)return;
        else if(grantMenu.activeSelf){ShowAdvanced();return;}
        else if(mainMenu.activeSelf){menu.SetActive(false);return;}
        OpenSettings();
    }
    bool watchingSettings,escapeHeld,escapeQueued,usePolling;
    EscapeListener escapeListener;
    [HideFromIl2Cpp]
    bool InSettings()=>ready&&root&&!failed&&!modal.activeSelf&&
        (menu.activeInHierarchy||roster.activeInHierarchy||options.activeInHierarchy);
    // Consume only Escape in the keyboard event, before Unity's Cancel action
    // can close a game panel underneath us. Never keep a pointer past the callback.
    [HideFromIl2Cpp]
    unsafe void FilterSettingsEscape(InputEventPtr evt,InputDevice device){
        try{
            if(usePolling||!watchingSettings||evt.handled)return;
            var keyboard=Keyboard.current;
            if(keyboard==null||device.deviceId!=keyboard.deviceId)return;
            int type=evt.type;
            if(type!=UnityEngine.InputSystem.LowLevel.StateEvent.Type&&
               type!=UnityEngine.InputSystem.LowLevel.DeltaStateEvent.Type)return;
            var key=keyboard.escapeKey;
            var state=UnityEngine.InputSystem.InputControlExtensions.GetStatePtrFromStateEvent(key,evt);
            if(state==null)return;
            if(key.ReadUnprocessedValueFromState(state)<.5f){escapeHeld=false;return;}
            if(!escapeHeld&&(!InSettings()||key.isPressed))return;
            key.WriteValueIntoState(0f,state);
            if(!escapeHeld)escapeQueued=true;
            escapeHeld=true;
        }catch(Exception ex){
            usePolling=true;
            escapeHeld=false;
            Steward.Self.Log.LogWarning("Settings Escape filter: "+ex.Message);
        }
    }
    [HideFromIl2Cpp]
    void WatchSettings(){
        if(watchingSettings)return;
        watchingSettings=true;
        if(usePolling)return;
        try{
            EscapeListener listener=(Action<InputEventPtr,InputDevice>)FilterSettingsEscape;
            Inputs.onEvent+=listener;
            escapeListener=listener;
        }catch(Exception ex){usePolling=true;Steward.Self.Log.LogWarning("Using keyboard polling: "+ex.Message);}
    }
    [HideFromIl2Cpp]
    void TickSettingsInput(){
        try{
            if(!Application.isFocused){escapeHeld=escapeQueued=false;return;}
            if(!InSettings()){
                escapeQueued=false;
                if(!escapeHeld)StopSettingsInput();
                return;
            }
            if(escapeQueued||Keyboard.current?.escapeKey.wasPressedThisFrame==true){
                escapeQueued=false;
                BackFromSettings();
            }
        }catch(Exception ex){
            StopSettingsInput();
            Steward.Self.Log.LogWarning("Settings Escape: "+ex.Message);
        }
    }
    [HideFromIl2Cpp]
    void StopSettingsInput(){
        watchingSettings=escapeHeld=escapeQueued=false;
        if(escapeListener==null)return;
        try{Inputs.onEvent-=escapeListener;escapeListener=null;}
        catch(Exception ex){usePolling=true;Steward.Self.Log.LogWarning("Settings input cleanup: "+ex.Message);}
    }
    public void OnDestroy(){StopSettingsInput();}
    [HideFromIl2Cpp]
    void OpenSettings(){
        if(running||homePending||modal.activeSelf||options.activeSelf||roster.activeSelf)return;
        if(Common.Player==null)return;
        passMenu.SetActive(false);dailyMenu.SetActive(false);grantMenu.SetActive(false);advancedMenu.SetActive(false);
        mainMenu.SetActive(true);menu.SetActive(true);PlaceLedger();
        WatchSettings();
    }
    [HideFromIl2Cpp]
    void BuildExclusions(){
        try{
            if(System.IO.File.Exists(ExclusionPath)){
                var loaded=System.IO.File.ReadAllLines(ExclusionPath).Select(int.Parse).ToArray();
                excluded.Clear();excluded.UnionWith(loaded);
            }
        }catch(Exception e){Steward.Self.Log.LogWarning(e.Message);}
        roster=Node(root.transform,"People",0,0,0,0);
        var rt=roster.GetComponent<RectTransform>();rt.anchorMin=Vector2.zero;rt.anchorMax=Vector2.one;rt.offsetMin=rt.offsetMax=Vector2.zero;
        roster.AddComponent<Image>().color=new Color(0,0,0,.65f);
        var body=Node(roster.transform,"Roster",-370,-310,740,620,.5f,.5f);
        rosterTitle=PageHeading(body,740,"排除人物");
        Label(Node(body.transform,"Help",24,52,692,45),"点击人物切换状态。一键上人和清扫都会跳过已排除的人物。",18,ivory,Anchor.Center);
        for(int i=0;i<personRows.Length;i++){
            int row=i;
            personButtons[i]=Node(body.transform,"Person",24+350*(i%2),104+62*(i/2),342,53);
            personRows[i]=LedgerButton(personButtons[i],"",()=>TogglePerson(row),true,17);
            personRows[i].alignment=Anchor.MidlineRight;
            var name=rosterNames[i]=Label(Node(personButtons[i].transform,"Name",22,0,224,53),"",19,ivory,Anchor.MidlineLeft);
            name.enableWordWrapping=false;name.overflowMode=TextOverflowModes.Ellipsis;hudLabels.Add(name);
        }
        Trim(body,24,486,692,1,brass);Trim(body,370,486,5,5,gold,0,1,true);
        Label(Node(body.transform,"Note",0,494,740,44),"可照常手动放人。按角色类型保存，所有存档共用。",17,muted,Anchor.Center);
        LedgerButton(Node(body.transform,"Prev",24,550,132,46),"上一页",()=>{rosterPage--;DrawRoster();},false);
        LedgerButton(Node(body.transform,"Next",166,550,132,46),"下一页",()=>{rosterPage++;DrawRoster();},false);
        LedgerButton(Node(body.transform,"Reset",308,550,190,46),"只排除主角",()=>SavePeople(new HashSet<int>{Hero}),false);
        LedgerButton(Node(body.transform,"Back",508,550,98,46),"返回",BackFromSettings,false);
        LedgerButton(Node(body.transform,"Close",616,550,98,46),"完成",()=>roster.SetActive(false),true);
        roster.SetActive(false);
    }
    [HideFromIl2Cpp]
    void OpenRoster(){
        if(running||modal.activeSelf||options.activeSelf||Common.Player==null)return;
        var map=new Dictionary<int,string>{{Hero,"主角"}};
        void Include(Card c){
            if(c==null||!CardExtensions.IsChar(c))return;
            int key=PersonKey(c);if(map.ContainsKey(key))return;
            string name=Regex.Replace(CardExtensions.GetName(c)??c.data?.name??key.ToString(),"<[^>]*>","").Trim();
            map[key]=name.Length>10?name.Substring(0,9)+"…":name;
        }
        var p=Common.Player;var cards=p.cards;
        for(int i=0;i<cards.Count;i++)if(cards[i]!=null&&CardExtensions.IsHandCard(cards[i]))Include(cards[i]);
        var rites=p.rites;
        for(int i=0;i<rites.Count;i++){
            var r=rites[i];if(r==null||!r.is_show||r.IsCleaned||r.cards==null)continue;
            var defs=r.data?.cards_slot;
            for(int j=0;j<r.cards.Count;j++){
                string k="s"+(j+1);
                if(defs!=null&&defs.ContainsKey(k)&&!defs[k].is_enemy&&!defs[k].open_adsorb)Include(r.cards[j]);
            }
        }
        foreach(int id in excluded)if(!map.ContainsKey(id))map[id]="未在队 · "+id;
        members.Clear();
        foreach(var entry in map.OrderBy(x=>x.Key==Hero?0:excluded.Contains(x.Key)?1:2).ThenBy(x=>x.Key))
            members.Add((entry.Key,entry.Value));
        rosterPage=0;DrawRoster();roster.SetActive(true);
    }
    [HideFromIl2Cpp]
    void DrawRoster(){
        int pages=(members.Count+11)/12;
        rosterPage=(rosterPage+pages)%pages;
        rosterTitle.text="排除人物    "+(rosterPage+1)+" / "+pages;
        for(int i=0;i<12;i++){
            int j=rosterPage*12+i;
            personButtons[i].SetActive(j<members.Count);
            if(j>=members.Count)continue;
            var m=members[j];bool skip=excluded.Contains(m.key);
            rosterNames[i].text=m.name;
            rosterNames[i].color=skip?muted:ivory;
            personRows[i].text=skip?"已排除":"可派遣";
            SetChoice(personRows[i],!skip);
            if(!skip)personRows[i].color=gold;
        }
    }
    [HideFromIl2Cpp]
    void TogglePerson(int row){
        int key=members[rosterPage*12+row].key;
        var next=new HashSet<int>(excluded);if(!next.Add(key))next.Remove(key);
        SavePeople(next);
    }
    [HideFromIl2Cpp]
    void SavePeople(HashSet<int> next){
        System.IO.File.WriteAllLines(ExclusionPath,next.OrderBy(x=>x).Select(x=>x.ToString()));
        excluded.Clear();excluded.UnionWith(next);
        exclusionCaption.text="排除人物   "+excluded.Count;
        DrawRoster();
    }
}

public partial class Board {
    // Top-left canvas units, independent of the game's resolution and UI scale.
    [HideFromIl2Cpp]
    static Vector2 ClampPanel(Vector2 point,Vector2 area,Vector2 size){
        return new Vector2(Math.Max(0,Math.Min(point.x,area.x-size.x)),
                           Math.Max(0,Math.Min(point.y,area.y-size.y)));
    }
    [HideFromIl2Cpp]
    static Vector2 Beside(Vector2 point,Vector2 area,Vector2 size){
        float right=point.x+PanelWidth+10;
        // Reserve space for the widest subpage, so changing pages never flips sides.
        float x=right+Math.Max(350,size.x)<=area.x?right:point.x-size.x-10;
        return ClampPanel(new Vector2(x,point.y),area,size);
    }
    [HideFromIl2Cpp]
    static Vector2 DragPoint(Vector2 start,Vector2 press,Vector2 current,float scale){
        if(scale<=0)return start;
        return new Vector2(start.x+(current.x-press.x)/scale,start.y-(current.y-press.y)/scale);
    }
    [HideFromIl2Cpp]
    void PlaceLedger(){
        var bounds=canvasRect.rect;
        if(bounds.width<=0||bounds.height<=0)return;
        var area=new Vector2(bounds.width,bounds.height);
        var p=ClampPanel(ledgerPosition,area,ledgerRect.sizeDelta);
        ledgerRect.anchoredPosition=new Vector2(p.x,-p.y);
        if(!menu||!menu.activeSelf)return;
        foreach(var page in new[]{mainMenu,passMenu,dailyMenu,advancedMenu,grantMenu}){
            var rt=page.GetComponent<RectTransform>();
            var at=Beside(p,area,rt.sizeDelta);
            rt.anchoredPosition=new Vector2(at.x,-at.y);
        }
    }
    [HideFromIl2Cpp]
    void SavePosition(){
        try{
            Steward.ledgerPosition.Value=(int)Math.Round(ledgerPosition.x)+","+(int)Math.Round(ledgerPosition.y);
        }catch(Exception ex){Steward.Self.Log.LogWarning("Ledger position: "+ex.Message);}
    }
    [HideFromIl2Cpp]
    void ResetPosition(){
        ledgerPosition=new Vector2(Left,Top);
        menu.SetActive(false);PlaceLedger();SavePosition();
    }
    [HideFromIl2Cpp]
    void BindDrag(GameObject header){
        var xy=Steward.ledgerPosition.Value.Split(',');
        if(xy.Length==2&&int.TryParse(xy[0],out int x)&&int.TryParse(xy[1],out int y)&&x>=0&&y>=0)
            ledgerPosition=new Vector2(x,y);
        try{
            var trigger=header.AddComponent<EventTrigger>();
            void Listen(EventTriggerType kind,Action<PointerEventData> callback){
                var entry=new EventTrigger.Entry{eventID=kind,callback=new EventTrigger.TriggerEvent()};
                entry.callback.AddListener((UnityEngine.Events.UnityAction<BaseEventData>)(Action<BaseEventData>)(raw=>{
                    try{
                        var e=raw.TryCast<PointerEventData>();
                        if(e!=null&&e.button==PointerEventData.InputButton.Left)callback(e);
                    }catch(Exception ex){Steward.Self.Log.LogWarning("Moving ledger: "+ex.Message);}
                }));
                trigger.triggers.Add(entry);
            }
            // Only actual drags consume the click. A tap still folds the ledger.
            Listen(EventTriggerType.BeginDrag,e=>{
                e.eligibleForClick=false;
                dragPointer=e.pointerId;
                var at=ledgerRect.anchoredPosition;
                dragStart=new Vector2(at.x,-at.y);
            });
            Listen(EventTriggerType.Drag,e=>{
                if(dragPointer!=e.pointerId)return;
                e.eligibleForClick=false;
                var r=canvasRect.rect;
                ledgerPosition=ClampPanel(DragPoint(dragStart,e.pressPosition,e.position,ledgerCanvas.scaleFactor),
                    new Vector2(r.width,r.height),ledgerRect.sizeDelta);
                PlaceLedger();
            });
            Listen(EventTriggerType.EndDrag,e=>{
                if(dragPointer!=e.pointerId)return;
                dragPointer=int.MinValue;SavePosition();
            });
        }catch(Exception ex){Steward.Self.Log.LogWarning("Ledger drag unavailable: "+ex);}
    }
}

// Only accelerate the UI, never simulate or replace the game's settlement operations.
public partial class Board {
    // Unknown results (including branch events added by other mods) stay manual.
    static readonly Dictionary<string,string> routine=new(){
        // 5000001
        {"74eeef56-b9a2-4f96-8dbd-e08a59de5f52","无人管理，无收入"},
        {"8cef40ec-5c96-4052-9316-247afad2498a","家业收入 +5 金"},
        {"6968b848-6340-4b5c-a7cd-cc1e55a5889f","家业收入 +3 金"},
        {"51a25a26-cf59-4388-bc56-6a9c623fbf4d","家业收入 +2 金"},
        {"59db67dd-1213-4a36-b1a5-4b49f2f1e8e6","家业收入 +1 金"},
        {"882fe22e-3ace-4cb6-91ba-ef671d20e7c5","住所收益积累中"},
        {"67e00703-0c22-468b-80a7-0c16dc2155fa","住所收益 +3 金"},
        {"372797cf-4348-49c1-b33e-448277c3916c","住所收益积累中"},
        {"eacd20c7-8016-43ad-a8be-a29a627a1e20","住所收益 +1 金"},
        {"56699d6a-e173-4e03-9b66-fbc57fd9570e","住所收益积累中"},
        {"975b9b62-b347-4da4-ad37-125659e07e50","住所收益 +2 金"},
        {"0bfb56ad-03c5-4f9d-bdd1-c02d4643fc34","住所收益积累中"},
        {"e24f7f5f-f51d-4d9f-a607-becb8d80f44c","住所收益 +3 金"},
        {"6c076c77-7349-4b97-b228-2cf5736a9d78","住所收益积累中"},
        {"94f9ba24-1b5b-42cf-9959-1f0938e49932","住所收益 +5 金"},
        {"0930a273-e3a6-4b4e-8102-a7038c2f6a5d","鹿头装饰 +1 金"},
        {"7d6e94d4-c8c1-41f7-b226-5be6fa1e3579","牧民来往 +1 金"},
        {"a16f057f-4baa-47f4-a121-d064c88383b2","商人交易 +1 金"},
        {"d4f9d8a4-c372-47c4-8855-188127570d45","路途过远"},
        {"c4acb1a0-0e4c-4e96-a989-a8d058eebbcb","暂无租客"},
        {"10e1f2ae-117b-4d82-9a59-45208109c961","走私 +2 金"},
        {"7cb417eb-29fc-455e-bc0b-1bcbbc59b6ae","仆人招待 +1 金"},
        // 5001501
        {"81bf5599-f87c-4379-9f37-edbb6c19ab89","获得白银情报"},
        {"7e7ef731-b697-46ab-97c7-82f54945f983","获得青铜情报"},
        {"8735b7b0-b104-4188-b019-0ab7fa23b78b","获得岩石情报"},
        {"2f1e2c16-c6e9-4c88-9210-b06d3e626103","未获得情报"},
        {"bb79b48a-3e75-4bec-a6f3-48d034bc6031","热娜获得灵感"},
        // 5002006
        {"6b8fc265-fdf9-47a9-b50d-242e60e44575","已借书"},
        {"cf6f3216-7f38-4e76-aced-3236629c78d3","已购书"},
        {"1ec0b45c-1191-4a63-b8d3-c2a55aea48e8","只看未买"},
        {"ee25f6ce-ab2d-4f7d-af74-ca5e36bcf686","交流未果"},
        {"e986d241-01c0-46d0-a9b1-9da5ebed3489","获得支持"},
        {"ea3af9ee-fc6a-4e7e-8468-fe49d1a6bde1","交流未果"},
        {"1e490c2c-f659-4bf3-917d-19a159b2204c","获得情报"},
        {"1087d418-2833-46ce-b54a-42521277a706","热娜获得灵感"},
        {"9af93a50-7951-497a-912a-2f6ccfaab3ec","与奈费勒交换情报"},
        // 5000161: ordinary check-in and three receipts only. Never advance the badge upgrades.
        {"ee0eab8e-2b37-4a4a-99e6-1a7d6aaba762","已出示徽章"},
        {"d3c5f77f-af21-45f8-b5b8-37747c6af86b","已购书"},
        {"c878b258-95e0-40a9-b2a4-5c621a84718b","已购书"},
        {"7502c270-9fa8-4e91-950b-8c6f6e50d8f5","已购书"},
        // Only ordinary book hunts. Event triggers 5300176..178 and 5300601 stay manual.
        // 城外
        {"8405137f-80b8-41d2-9268-263532ffd293","暂无新书"},
        {"e8ffee86-31b5-4df7-8b06-9a908291ba2d","城外淘书"},
        {"d4dde6e2-1eae-4a9c-a041-8a0895e7aaeb","淘到书籍"},
        {"d0dafb76-c5e4-442e-a024-7b7cb009ab94","钱包被偷"},
        {"503dbb29-7953-4a38-a324-8a481e056d2c","热娜获得灵感"},
        {"d7cf3129-e9a1-4fdc-9ef7-21e4f3139036","淘书见闻"},
        // 上城
        {"b249aa4a-bf26-4525-add9-ab780cb5f5de","暂无新书"},
        {"2dd04f36-534f-45dd-a1cf-2e3a24bf198f","上城淘书"},
        {"f393cc2b-cd2f-43bd-bdd7-a6b589498133","淘到书籍"},
        {"edb755bf-1343-4d4f-8eaf-9af2b5bf062c","未成交，退回金币"},
        {"769e6782-f673-49a4-a3f6-5e3af706e90d","热娜获得灵感"},
        {"592fa927-c981-4ef9-9faa-e6139dae7dea","淘书见闻"},
        // 黑街
        {"42c52cc9-fc67-4c5b-8284-62ce8ce21cbb","暂无新书"},
        {"d9d5330f-d06f-4523-bcde-fd0f99c227fc","黑街淘书"},
        {"07af6bb4-a09d-49ac-a1f0-68deeb96ef64","淘到书籍"},
        {"4da1ee7d-ef57-4e37-859c-da32f5181e07","遭遇抢劫，同行者受伤"},
        {"3bbdea24-8545-45b3-b216-2a96112d1caa","热娜获得灵感"},
        {"757e5852-a0c2-48a6-95ea-4eded1f223df","淘书见闻"},
    };
    static bool FastEnabled(int id)=>id switch {
        5000001=>Steward.fastHome.Value,5001501=>Steward.fastBath.Value,
        5000161 or 5002006 or 5002036 or 5002037 or 5002038=>Steward.fastBooks.Value,_=>false
    };
    float nextResultPoll;
    IntPtr resultRite,lastAdvance;
    bool resultPaused,loggedResultError;
    int resultSteps,knownParts;
    string lastDisplay;
    readonly Dictionary<string,string> shortLines=new();
    readonly List<string> specialLines=new();
    [HideFromIl2Cpp]
    void ResetResult(IntPtr key){
        resultRite=key;lastAdvance=IntPtr.Zero;resultPaused=false;resultSteps=knownParts=0;
        lastDisplay=null;shortLines.Clear();specialLines.Clear();
    }
    [HideFromIl2Cpp]
    void IndexResultText(RiteNode data,int id){
        // Some lines are rendered before their Settlement is enqueued.
        // Leave choices, modded lines and story branches at the game's normal speed.
        if(data==null)return;
        bool hunt=id is 5002036 or 5002037 or 5002038;
        // The fourth success has the exact same text as a normal success.
        // Protect the story even before the game queues its settlement GUID.
        bool mayTrigger=hunt&&PlayerExtensions.GetCounter(Common.Player,7000330+(id-5002036))==3;
        foreach(var group in new[]{data.settlement_prior,data.settlement,data.settlement_extre}){
            if(group==null)continue;
            for(int i=0;i<group.Length;i++){
                var part=group[i];if(part==null)continue;
                string line=part.result_text;
                if(string.IsNullOrWhiteSpace(line))continue;
                if(!string.IsNullOrEmpty(part.guid)&&routine.TryGetValue(part.guid,out var summary))
                    shortLines[line]=summary;
                else if(!hunt||mayTrigger||!shortLines.ContainsKey(line)){
                    string literal=Regex.Split(line,@"\[[^\]]+\]").OrderByDescending(x=>x.Length).First();
                    if(literal.Length>=4)specialLines.Add(literal.Substring(0,Math.Min(14,literal.Length)));
                }
            }
        }
    }
    [HideFromIl2Cpp]
    bool Ordinary(gameplay::RiteResultPanelController panel){
        var parts=panel.settlements;
        if(parts==null)return true;
        int n=parts.Count;
        if(n<knownParts)knownParts=0;
        for(int i=knownParts;i<n;i++){
            var part=parts[i];
            if(part==null||string.IsNullOrEmpty(part.guid)||!routine.TryGetValue(part.guid,out var brief))return false;
            var story=part.result_text;
            if(!string.IsNullOrEmpty(story))shortLines[story]=brief;
            lastDisplay=null;
        }
        knownParts=n;
        return true;
    }
    // The first library line can appear before the game queues its GUID.
    // Wait for a known receipt/check-in before even accelerating its typewriter.
    [HideFromIl2Cpp]
    bool LibraryReady(string text){
        if(!string.IsNullOrEmpty(text)){
            foreach(var marker in specialLines)if(text.Contains(marker))return false;
            foreach(var line in shortLines.Keys)if(text.Contains(line))return true;
        }
        return knownParts>0;
    }
    // Unity may have a pending text promise, a pre-roll wait or a dice prompt.
    // Use the same advance action as a normal click. Never press final Close or reroll.
    public void LateUpdate(){
        float now=Time.unscaledTime;
        if(now<nextResultPoll||failed||!root)return;
        nextResultPoll=now+.12f;
        try{
            var g=G.Inst;
            var panel=g&&g.isActiveAndEnabled&&!g.GameOver?g.riteResultPanel:null;
            if(!panel||!panel.isActiveAndEnabled||panel.noShow||panel.rite==null||
               !FastEnabled(panel.rite.id)||panel.finalPromise==null){
                if(resultRite!=IntPtr.Zero)ResetResult(IntPtr.Zero);
                return;
            }
            if(resultRite!=panel.rite.Pointer){
                ResetResult(panel.rite.Pointer);
                IndexResultText(panel.rite.data,panel.rite.id);
            }
            if(resultPaused||running||homePending||modal.activeSelf||menu.activeSelf||options.activeSelf||
               roster.activeSelf||g.CurrentDrag!=null||g.HasBagPanelShow()||
               (g.confirmController&&g.confirmController.gameObject.activeInHierarchy)||
               (g.optionController&&g.optionController.gameObject.activeInHierarchy)||
               (g.storyController&&g.storyController.gameObject.activeInHierarchy)||
               (g.promptController&&g.promptController.gameObject.activeInHierarchy))return;
            if(!Ordinary(panel)){resultPaused=true;return;}
            nextResultPoll=now+.035f;
            var view=panel.textResult;
            if(panel.rite.id==5000161&&!LibraryReady(view&&view.isActiveAndEnabled?view.Text:null))return;
            if(view&&view.isActiveAndEnabled){
                if(!view.TypeDone){
                    if(panel.textResultShowPromise!=null)view.ForceTypeDone();
                    return;
                }
                if(shortLines.Count>0||specialLines.Count>0){
                    var current=view.Text;
                    if(!string.IsNullOrEmpty(current)&&lastDisplay!=current){
                        foreach(var marker in specialLines)
                            if(current.Contains(marker)){resultPaused=true;return;}
                        string brief=current;
                        // Two home reward lines can have the same introductory sentence.
                        if(panel.rite.id!=5000161)
                            foreach(var line in shortLines.OrderByDescending(pair=>pair.Key.Length))
                                brief=brief.Replace(line.Key,line.Value);
                        if(brief!=current)view.Text=brief;
                        lastDisplay=brief;
                    }
                }
            }
            var count=panel.riteResultDiceCountPromptController;
            var intro=panel.riteResultDicePromptController;
            bool rolled=count&&count.IsShowing;
            if(rolled&&(count.GoldAddCount>0||count.RedrawUsed||count.BlockAction)){
                if(count.GoldAddCount>0||count.RedrawUsed)resultPaused=true;
                return;
            }
            // The same prompt may remain visible for several frames during a fade.
            // Advance only once per pending request. Never advance the final result.
            var prompt=rolled?count.ShowPromise:intro&&intro.IsShowing?intro.ShowPromise:
                panel.showWaiting?panel.waitingPromise:null;
            if(prompt==null||prompt.Pointer==lastAdvance||panel.rite?.Pointer!=resultRite)return;
            if(++resultSteps>48){resultPaused=true;return;}
            lastAdvance=prompt.Pointer;
            nextResultPoll=now+.09f;
            panel.DoNext();
        }catch(Exception ex){
            resultPaused=true;
            if(!loggedResultError){loggedResultError=true;Steward.Self.Log.LogWarning("Manual settlement fallback: "+ex);}
        }
    }
}
// Sweep only known rites. Position is one-based, matching the config keys s1, s2, ...
public partial class Board {
    static readonly int[] defaults={
        5001001,5000133,5002036,5002037,5002038,5000001,5002006,
        5001501,5000135,5000140,5000789,5004001,5003025,5008123,
        5000136,5000134,5000132,5000060,5006009,5006685,5006677
    };
    static readonly Dictionary<int,(int slot,int amount)> prices=new(){
        {5002036,(3,3)},{5002037,(3,3)},{5002038,(3,3)},{5002006,(3,1)},
        {5001501,(2,1)},{5008123,(2,1)},{5000136,(2,3)},{5000132,(2,5)},
        {5000060,(2,9)},{5006009,(2,30)},{5006685,(3,10)},{5006677,(2,5)}
    };
    static string SweepPath=>System.IO.Path.Combine(BepInEx.Paths.ConfigPath,"DailySteward.sweep.txt");
    readonly List<int> priority=new(defaults);
    readonly HashSet<int> off=new(prices.Where(x=>x.Value.amount>=5).Select(x=>x.Key));
    readonly List<int> queue=new();
    readonly List<string> skipped=new();
    readonly Text[] labels=new Text[7], switches=new Text[7];
    GameObject sweepBar,options;
    Text sweepText,settingsTitle;
    int settingsPage,cursor,success,paidGold,originBag,day,taskId;
    readonly Dictionary<int,int> pendingSeats=new();
    IntPtr owner;
    bool running;
    // At most one mutation per Update. Keep polling until native UI checks pass.
    const float StepInterval=.015f, OpenInterval=.035f;
    float summaryUntil,deadline,delay,openUntil;
    bool awaitingOpen;
    string summary="";
    enum Phase {Next,Fill,Confirm,Close}
    Phase phase;
    [HideFromIl2Cpp]
    void BuildSweep(){
        try{
            allowVisitGold=System.IO.File.Exists(VisitPath)&&System.IO.File.ReadAllText(VisitPath).Trim()=="1";
        }catch(Exception ex){Steward.Self.Log.LogWarning(ex.Message);}
        try{
            if(System.IO.File.Exists(SweepPath)){
                var data=System.IO.File.ReadAllLines(SweepPath).Select(int.Parse).ToArray();
                if(data.Select(Math.Abs).OrderBy(x=>x).SequenceEqual(defaults.OrderBy(x=>x))){
                    priority.Clear();off.Clear();
                    foreach(int x in data){priority.Add(Math.Abs(x));if(x<0)off.Add(-x);}
                }
            }
        }catch(Exception ex){Steward.Self.Log.LogWarning(ex.Message);}
        sweepBar=Node(box.transform,"Sweep",12,0,ContentWidth,42);
        sweepText=LedgerButton(Node(sweepBar.transform,"Start",0,0,120,42),"一键清扫",StartSweep,true,18);
        var unload=Node(sweepBar.transform,"Unequip",128,0,112,42);
        unloadText=LedgerButton(unload,"一键卸装",UnloadGear,false,17);
        unloadButton=unload.GetComponent<Button>();
        options=Node(root.transform,"SweepSettings",0,0,0,0);
        var rt=options.GetComponent<RectTransform>();rt.anchorMin=Vector2.zero;rt.anchorMax=Vector2.one;rt.offsetMin=rt.offsetMax=Vector2.zero;
        options.AddComponent<Image>().color=new Color(0,0,0,.65f);
        var panel=Node(options.transform,"Priority",-325,-325,650,650,.5f,.5f);
        settingsTitle=PageHeading(panel,650,"清扫顺序");
        visitPolicy=SettingRow(Node(panel.transform,"VisitPayment",24,56,602,44),"书店和浴场无卡或关闭用卡时",()=>{
            ToggleVisitGold();DrawOrder();
        });
        for(int i=0;i<7;i++){
            int row=i,y=112+i*58;
            labels[i]=Label(Node(panel.transform,"Name",32,y,302,46),"",19,ivory,Anchor.MidlineLeft);
            labels[i].enableWordWrapping=false;labels[i].enableAutoSizing=true;
            labels[i].fontSizeMin=14;labels[i].fontSizeMax=19;hudLabels.Add(labels[i]);
            switches[i]=LedgerButton(Node(panel.transform,"Enabled",344,y,108,46),"",()=>EditOrder(row,0),true,17);
            LedgerButton(Node(panel.transform,"Up",462,y,77,46),"上移",()=>EditOrder(row,-1),false);
            LedgerButton(Node(panel.transform,"Down",549,y,77,46),"下移",()=>EditOrder(row,1),false);
        }
        Trim(panel,24,519,602,1,brass);Trim(panel,325,519,5,5,gold,0,1,true);
        Label(Node(panel.transform,"Note",18,525,614,50),"关闭清扫仍会提醒。打开任务可取消提醒。\n鳄鱼池需先手动放入罪证。",16,muted,Anchor.Center);
        LedgerButton(Node(panel.transform,"Prev",24,582,145,45),"上一页",()=>{settingsPage=(settingsPage+2)%3;DrawOrder();},false);
        LedgerButton(Node(panel.transform,"Next",179,582,145,45),"下一页",()=>{settingsPage=(settingsPage+1)%3;DrawOrder();},false);
        LedgerButton(Node(panel.transform,"Back",334,582,141,45),"返回",BackFromSettings,false);
        LedgerButton(Node(panel.transform,"Done",485,582,141,45),"完成",()=>options.SetActive(false),true);
        options.SetActive(false);
    }
    [HideFromIl2Cpp]
    void DrawOrder(){
        settingsTitle.text="清扫顺序     "+(settingsPage+1)+" / 3";
        visitPolicy.text=allowVisitGold?"付 1 金":"跳过";
        SetChoice(visitPolicy,allowVisitGold);
        for(int i=0;i<7;i++){
            int k=settingsPage*7+i,id=priority[k];
            labels[i].text=(k+1)+"   "+names[id]+(PassId(id)!=0?"   "+(UsePass(id)?PassName(id):allowVisitGold?"1 金":"用卡关闭，跳过"):
                prices.TryGetValue(id,out var pay)?"   "+pay.amount+" 金":"");
            switches[i].text=!Tracked(id)?"未提醒":off.Contains(id)?"已关闭":"已开启";
            bool enabled=Tracked(id)&&!off.Contains(id);
            labels[i].color=enabled?ivory:muted;
            SetChoice(switches[i],enabled);
        }
    }
    [HideFromIl2Cpp]
    void EditOrder(int row,int direction){
        int i=settingsPage*7+row,j=i+direction;
        if(j<0||j>=priority.Count)return;
        int id=priority[i];
        if(direction==0){
            if(!Tracked(id)){
                overrides.Remove(id);
                System.IO.File.WriteAllLines(Prefs,overrides.Select(x=>x.ToString()));
                off.Remove(id);
            }else if(!off.Add(id))off.Remove(id);
        }else{
            priority[i]=priority[j];priority[j]=id;settingsPage=j/7;
        }
        DrawOrder();
        System.IO.File.WriteAllLines(SweepPath,priority.Select(x=>(off.Contains(x)?-x:x).ToString()));
    }
    [HideFromIl2Cpp]
    static bool Busy(G g)=>g.riteSettling||g.CurrentDrag!=null||g.HasBagPanelShow()||
        (g.confirmController&&g.confirmController.gameObject.activeInHierarchy)||
        (g.optionController&&g.optionController.gameObject.activeInHierarchy)||
        (g.storyController&&g.storyController.gameObject.activeInHierarchy)||
        (g.promptController&&g.promptController.gameObject.activeInHierarchy)||
        (g.riteResultPanel&&g.riteResultPanel.gameObject.activeInHierarchy);
    [HideFromIl2Cpp]
    static bool Eligible(Rite r)=>r!=null&&r.is_show&&!r.IsCleaned&&r.data!=null&&!r.start;
    Text unloadText;
    Button unloadButton;
    float unloadUntil,unloadCooldown;
    GameObject dress;
    Text dressText;
    float dressUntil;
    IntPtr dressRite;
    [HideFromIl2Cpp]
    static List<(S seat,Card owner)> DressTargets(P panel){
        var result=new List<(S seat,Card owner)>();
        var seen=new HashSet<int>();
        var slots=panel.Slots;
        for(int i=0;slots!=null&&i<slots.Count;i++){
            var seat=slots[i];
            if(!seat||seat.Slot==null||seat.Slot.is_enemy||!seat.gameObject.activeInHierarchy)continue;
            var person=seat.Current;
            if(person==null||!CardExtensions.IsChar(person)||!CardExtensions.IsHandCard(person)||
               !seat.CanMove(person)||!seen.Add(person.uid))continue;
            result.Add((seat,person));
        }
        return result.OrderBy(x=>x.seat.Index).ToList();
    }
    [HideFromIl2Cpp]
    void DrawDress(P panel,float now){
        if(now<dressUntil&&dressRite==panel.Current.Pointer)return;
        int people=DressTargets(panel).Count;
        dressText.text=people==0?"全队穿装 · 请先上人":"全队穿装 · "+people+" 人";
    }
    // Each row is a person's equipment slot. Each real column is one unique
    // hand card. A zero-cost spare column lets a row keep its current item.
    [HideFromIl2Cpp]
    static List<(S seat,Card owner,Card item,Card old,int gain)> TeamPlan(Player p,
        List<(S seat,Card owner,Func<Card,int> score)> team,HashSet<(int,int)> rejected){
        var result=new List<(S,Card,Card,Card,int)>();
        var rows=new List<(S seat,Card owner,Func<Card,int> score,string slot,Card old,int baseline)>();
        var kinds=new HashSet<string>();
        foreach(var (seat,owner,score) in team){
            var slots=owner.equip_slots;
            var seen=new HashSet<string>();
            for(int j=0;slots!=null&&j<slots.Count;j++){
                string slot=slots[j];
                if(string.IsNullOrEmpty(slot)||slot=="jewel"||!seen.Add(slot))continue;
                var old=CardExtensions.FindEquip(owner,slot);
                if(old!=null&&CardExtensions.GetTag(old,"equipment",false)<=0)continue;
                rows.Add((seat,owner,score,slot,old,old==null?0:score(old)));
                kinds.Add(slot);
            }
        }
        if(rows.Count==0)return result;
        var items=new List<Card>();
        var used=new HashSet<int>(team.Select(x=>x.owner.uid));
        var hand=PlayerExtensions.GetHandCards(p);
        for(int j=0;j<hand.Count;j++){
            var item=hand[j];
            if(item==null||!used.Add(item.uid)||!CardExtensions.IsHandCard(item)||
               CardExtensions.GetTag(item,"equipment",false)<=0)continue;
            var cc=CC.SafeGetController(item);
            if(cc&&cc.slot!=null)continue;
            items.Add(item);
        }
        if(items.Count==0)return result;
        items.Sort((a,b)=>a.uid.CompareTo(b.uid));
        var byKind=new Dictionary<string,List<int>>();
        foreach(string kind in kinds){
            var indices=byKind[kind]=new List<int>();
            for(int j=0;j<items.Count;j++)
                if(CardExtensions.GetTag(items[j],kind,false)>0)indices.Add(j);
        }
        int n=rows.Count,m=items.Count;
        var cost=new long[n,m+n];
        // Maximize total stat gain first. On a tie prefer more upgrades,
        // then fill empty slots before replacing currently worn equipment.
        long scale=(long)(n+1)*(n+1);
        for(int i=0;i<n;i++){
            var row=rows[i];
            foreach(int j in byKind[row.slot]){
                var item=items[j];
                if(rejected.Contains((row.owner.uid,item.uid)))continue;
                int points=row.score(item);
                int gain=points-row.baseline;
                if(points<=0||gain<=0||!CardExtensions.CanEquip(row.owner,item,out int current)||
                   current!=(row.old?.uid??0))continue;
                cost[i,j]=-scale*gain-(n+1)-(row.old==null?1:0);
            }
        }
        var chosen=BestColumns(cost);
        for(int i=0;i<n;i++){
            int j=chosen[i];
            if(j>=m||cost[i,j]>=0)continue;
            var row=rows[i];
            result.Add((row.seat,row.owner,items[j],row.old,row.score(items[j])-row.baseline));
        }
        return result;
    }
    // A seated character lives in the event, not in the hand. Only move the
    // equipment. The controller removes the hand view and clears its selection.
    [HideFromIl2Cpp]
    static bool PutOn(G g,Player p,S seat,Card owner,Card item,Card old){
        if(!InCards(p,item)||!CardExtensions.CanEquip(owner,item,out int current)||
           current!=(old?.uid??0)||old!=null&&!CardExtensions.ContainsEquip(owner,old))return false;
        bool valid=seat.IsCardSatisified(owner);
        bool addOwn=old!=null&&!CardExtensions.IsHandCard(old);
        bool applied=false;
        try{
            if(old!=null)ReturnGear(p,owner,old);
            g.RemoveCard(item);
            if(InCards(p,item))throw new InvalidOperationException("Hand retained equipment");
            CardExtensions.AddEquip(owner,item);
            if(!CardExtensions.ContainsEquip(owner,item))throw new InvalidOperationException("Gear was not attached");
            if(valid&&!seat.IsCardSatisified(owner))return false;
            applied=true;
            return true;
        }finally{
            if(!applied){
                if(CardExtensions.ContainsEquip(owner,item))CardExtensions.RemoveEquipByUId(owner,item.uid);
                if(!InCards(p,item))PlayerExtensions.AddCard(p,item);
                if(old!=null&&!CardExtensions.ContainsEquip(owner,old)){
                    if(InCards(p,old))PlayerExtensions.RemoveCard(p,old.uid);
                    if(addOwn&&CardExtensions.IsHandCard(old))CardExtensions.RemoveTag(old,"own",1);
                    CardExtensions.AddEquip(owner,old);
                }
            }
        }
    }
    [HideFromIl2Cpp]
    void DressTeam(){
        var g=G.Inst;var p=Common.Player;
        if(!g||p==null||!g.HasRitePanelShow()||running||homePending||modal.activeSelf||InSettings())return;
        var panel=g.ritePanel;var rite=panel.Current;
        if(rite==null)return;
        dressRite=rite.Pointer;dressUntil=Time.unscaledTime+3.5f;
        if(g.GameOver||Busy(g)||g.HasCardInfoShow()||panel.slotPopsRunning||Time.unscaledTime<ignoreClockUntil||
           (g.NextRoundMask&&g.NextRoundMask.activeInHierarchy)){dressText.text="请先关闭弹窗或等候结算";return;}
        if(rite.start&&!rite.data.auto_begin){dressText.text="任务已开始";return;}
        var targets=DressTargets(panel);
        if(targets.Count==0){dressText.text="请先放入可穿装的人物";return;}
        int count=0,gain=0,day=p.round;
        var changed=new Dictionary<int,Card>();
        var log=new List<string>();
        var rejected=new HashSet<(int,int)>();
        try{
            var team=new List<(S seat,Card owner,Func<Card,int> score)>();
            foreach(var (seat,owner) in targets){
                var score=SlotScore(rite,seat.Index+1);
                if(score!=null)team.Add((seat,owner,score));
                else log.Add($"s{seat.Index+1} no stats");
            }
            if(team.Count==0){dressText.text="没有明确的卡槽属性";return;}
            // A swap can free an upgrade for a teammate. Re-plan only for
            // returned cards or a rejected pairing. Every swap must improve.
            bool again=true;
            for(int pass=0;again&&pass<=team.Count;pass++){
                again=false;
                var plan=TeamPlan(p,team,rejected);
                foreach(var choice in plan){
                    var seat=choice.seat;var owner=choice.owner;
                    if(Common.Player?.Pointer!=p.Pointer||p.round!=day||!g.HasRitePanelShow()||
                       panel.Current?.Pointer!=rite.Pointer||g.riteSettling||g.GameOver||
                       seat.Current?.uid!=owner.uid||!seat.CanMove(owner)){
                        dressText.text="事件已变化 · 已停止";return;
                    }
                    if(!PutOn(g,p,seat,owner,choice.item,choice.old)){
                        rejected.Add((owner.uid,choice.item.uid));again=true;
                        log.Add($"s{seat.Index+1} rejected {choice.item.uid}");continue;
                    }
                    count++;gain+=choice.gain;
                    changed[owner.uid]=owner;
                    if(choice.old!=null)again=true;
                    log.Add($"s{seat.Index+1} {owner.id} +{choice.gain} item={choice.item.id}/{choice.item.uid}");
                }
            }
            dressText.text=count>0?$"提升 {changed.Count} 人 · {count} 件 · +{gain}":
                rejected.Count>0?"装备不符合卡槽要求":"全队暂无可提升装备";
            Steward.Self.Log.LogInfo($"Team dress rite={rite.id} people={changed.Count}/{targets.Count} items={count} gain={gain} "+string.Join(", ",log));
        }catch(Exception ex){
            dressText.text="穿装已停止，请检查装备";
            Steward.Self.Log.LogError("Team dress stopped: "+ex);
        }finally{
            refresh=0;
            if(g&&Common.Player?.Pointer==p.Pointer&&p.round==day&&(count>0||rejected.Count>0)){
                g.NeedUpdateHandCards=true;
                if(count>0){
                    g.RequestSavePlayer();
                    p.NotifyCardsChanged();
                    if(panel&&panel.Current?.Pointer==rite.Pointer)
                        foreach(var owner in changed.Values)g.RequestUpdateRite(owner);
                }
            }
        }
    }
    // Select only gear occupying a real slot. Narrative attachments can live in
    // equips too, as can nested gems. Neither belongs in this operation.
    [HideFromIl2Cpp]
    static List<(Card owner,Card item)> GearInHand(Player p){
        var result=new List<(Card,Card)>();
        var unavailable=new HashSet<int>();
        var rites=p.rites;
        for(int i=0;rites!=null&&i<rites.Count;i++){
            var seated=rites[i]?.cards;
            for(int j=0;seated!=null&&j<seated.Count;j++){
                var card=seated[j];if(card!=null)unavailable.Add(card.uid);
            }
        }
        var occupied=new HashSet<int>(unavailable);
        var table=p.cards;
        for(int i=0;i<table.Count;i++)if(table[i]!=null)unavailable.Add(table[i].uid);
        var hand=PlayerExtensions.GetHandCards(p);
        for(int i=0;i<hand.Count;i++){
            var person=hand[i];
            if(person==null||occupied.Contains(person.uid)||!CardExtensions.IsChar(person)||!CardExtensions.IsHandCard(person)||
               person.equips==null||person.equips.Count==0)continue;
            var cc=CC.SafeGetController(person);
            if(cc&&cc.slot!=null)continue;
            var slots=person.equip_slots;
            for(int j=0;slots!=null&&j<slots.Count;j++){
                var slot=slots[j];
                if(string.IsNullOrEmpty(slot)||slot=="jewel")continue;
                var item=CardExtensions.FindEquip(person,slot);
                if(item!=null&&item.uid>0&&CardExtensions.GetTag(item,"equipment",false)>0&&
                   unavailable.Add(item.uid))result.Add((person,item));
            }
        }
        return result;
    }
    // Mirror CardEquip's swap-out branch. DoRemoveEquip is the vanish path.
    [HideFromIl2Cpp]
    static void ReturnGear(Player p,Card owner,Card item){
        bool addOwn=!CardExtensions.IsHandCard(item);
        try{
            var removed=CardExtensions.RemoveEquipByUId(owner,item.uid);
            if(removed==null||removed.Pointer!=item.Pointer)throw new InvalidOperationException("Unexpected equip uid");
            if(addOwn)CardExtensions.AddTag(item,"own",1);
            PlayerExtensions.AddCard(p,item);
            if(!InCards(p,item))throw new InvalidOperationException("Gear not returned to hand");
        }catch{
            // A change listener can fail after insertion. Never duplicate a committed card.
            if(!InCards(p,item)&&!CardExtensions.ContainsEquip(owner,item)){
                if(addOwn&&CardExtensions.IsHandCard(item))CardExtensions.RemoveTag(item,"own",1);
                CardExtensions.AddEquip(owner,item);
            }
            throw;
        }
    }
    [HideFromIl2Cpp]
    void UnloadGear(){
        var g=G.Inst;var p=Common.Player;float now=Time.unscaledTime;
        if(!g||p==null||now<unloadCooldown||running||homePending||modal.activeSelf||InSettings())return;
        unloadUntil=now+3;
        if(!g.isActiveAndEnabled||g.GameOver||g.HasRitePanelShow()||Busy(g)||g.HasCardInfoShow()||
           g.cardDropManager==null||now<ignoreClockUntil||(g.NextRoundMask&&g.NextRoundMask.activeInHierarchy)){
            unloadText.text="请先回地图";return;
        }
        unloadCooldown=now+.6f;
        int count=0,day=p.round;
        var changed=new HashSet<int>();
        try{
            foreach(var (owner,item) in GearInHand(p)){
                if(Common.Player?.Pointer!=p.Pointer||p.round!=day||g.riteSettling||g.GameOver)break;
                if(!CardExtensions.ContainsEquip(owner,item))continue;
                ReturnGear(p,owner,item);
                count++;
                if(changed.Add(owner.uid))g.RequestUpdateRite(owner);
                int bag=item.bag>=0&&item.bag<4?item.bag:p.BagIndex;
                g.cardDropManager.BackToHandOrBag(item,bag,0,true);
            }
            unloadText.text=count==0?"暂无可卸":"已卸 "+count+" 件";
            Steward.Self.Log.LogInfo($"Unequip day={day} people={changed.Count} items={count}");
        }catch(Exception ex){
            unloadText.text="卸装已停止";
            Steward.Self.Log.LogError("Unequip stopped: "+ex);
        }finally{
            refresh=0;
            if(Common.Player?.Pointer==p.Pointer&&p.round==day&&g){
                g.NeedUpdateHandCards=true;
                if(count>0)g.RequestSavePlayer();
            }
        }
    }
    [HideFromIl2Cpp]
    void StartSweep(){
        if(running){FinishSweep("已停止");return;}
        var g=G.Inst;
        if(!g||g.HasRitePanelShow()||homePending||modal.activeSelf||options.activeSelf)return;
        if(Busy(g)){summary="请先关闭弹窗";summaryUntil=Time.unscaledTime+3;return;}
        var p=Common.Player;
        queue.Clear();skipped.Clear();cursor=success=paidGold=0;
        var rites=p.rites;
        foreach(int id in priority){
            if(off.Contains(id)||!Tracked(id))continue;
            for(int i=0;i<rites.Count;i++){
                var r=rites[i];
                if(r!=null&&r.id==id&&Eligible(r)&&!queue.Contains(r.uid)){
                    queue.Add(r.uid);
                }
            }
        }
        owner=p.Pointer;day=p.round;originBag=p.BagIndex;
        running=true;phase=Phase.Next;delay=refresh=0;
        if(queue.Count==0)FinishSweep("暂无待办");
    }
    [HideFromIl2Cpp]
    static Card At(Rite r,int pos)=>r.cards!=null&&r.cards.Count>=pos?r.cards[pos-1]:null;
    [HideFromIl2Cpp]
    void FinishSweep(string message){
        running=false;refresh=0;
        summary=message??("成"+success+" 跳"+skipped.Count+" "+paidGold+"金");
        summaryUntil=Time.unscaledTime+5;
        Steward.Self.Log.LogInfo("Sweep "+summary+" "+string.Join(", ",skipped));
        var g=G.Inst;
        if(g&&Common.Player?.Pointer==owner&&Common.Player.BagIndex!=originBag&&!g.HasRitePanelShow()&&!Busy(g))
            g.GetBagToggle(originBag).isOn=true;
    }
    [HideFromIl2Cpp]
    void EndTask(G g,string reason){
        homePool=null;
        if(reason!=null)skipped.Add(names[taskId]+" "+reason);
        else if(pendingSeats.Count==0)success++;
        phase=Phase.Close;deadline=Time.unscaledTime+5;
        if(g.HasRitePanelShow()&&g.ritePanel.Current?.uid==queue[cursor-1])g.ritePanel.OnClose();
        delay=Time.unscaledTime+StepInterval;
    }

    // auto_begin describes the end-of-day fallback. Closing an unconfirmed
    // panel returns its temporary cards, so commit through the game's Execute.
    [HideFromIl2Cpp]
    void SubmitStaffed(G g,P panel,Rite rite){
        pendingSeats.Clear();
        foreach(int k in seats[taskId]){
            Card c=At(rite,k);
            var slots=panel.Slots;
            for(int i=0;i<slots.Count;i++){
                var s=slots[i];
                if(s&&s.Index+1==k){c=s.Current??c;break;}
            }
            if(c!=null&&CardExtensions.IsChar(c))pendingSeats[k]=c.uid;
        }
        if(pendingSeats.Count==0){EndTask(g,"无人可派");return;}
        if(!panel.CheckConfirm()){
            pendingSeats.Clear();
            EndTask(g,"启动条件未满足");return;
        }
        phase=Phase.Confirm;deadline=Time.unscaledTime+6;delay=Time.unscaledTime+StepInterval;
        Steward.Self.Log.LogInfo($"Sweep execute {taskId} uid={rite.uid} seats={pendingSeats.Count}");
        panel.OnConfirm();
    }
    [HideFromIl2Cpp]
    bool SeatsSaved(Rite r){
        foreach(var pair in pendingSeats)
            if(At(r,pair.Key)?.uid!=pair.Value)return false;
        return true;
    }
    [HideFromIl2Cpp]
    void TickSweep(G g){
        if(!running||Time.unscaledTime<delay)return;
        float now=Time.unscaledTime;
        delay=now+StepInterval;
        var p=Common.Player;
        if(owner!=p.Pointer||day!=p.round||Busy(g)){FinishSweep("已暂停");return;}
        var panel=g.ritePanel;
        bool open=g.HasRitePanelShow();
        if(phase==Phase.Close){
            if(open){
                if(now>deadline)FinishSweep("请检查任务");
                return;
            }
            if(pendingSeats.Count>0){
                var saved=p.rites;
                bool committed=false;
                for(int i=0;i<saved.Count;i++){
                    var r=saved[i];
                    if(r==null||r.uid!=queue[cursor-1])continue;
                    committed=r.id==taskId&&r.start&&SeatsSaved(r);break;
                }
                if(!committed){FinishSweep(names[taskId]+"未保留人选");return;}
                Steward.Self.Log.LogInfo($"Sweep verified {taskId} uid={queue[cursor-1]} seats={pendingSeats.Count}");
                pendingSeats.Clear();success++;
            }
            phase=Phase.Next;
        }
        if(phase==Phase.Next){
            if(open){FinishSweep("已停止");return;}
            if(cursor==queue.Count){FinishSweep(null);return;}
            int uid=queue[cursor++];
            var list=p.rites;
            for(int i=0;i<list.Count;i++){
                var r=list[i];
                if(r==null||r.uid!=uid||!Eligible(r))continue;
                taskId=r.id;
                if(!priority.Contains(taskId)||off.Contains(taskId)||!Tracked(taskId))return;
                phase=Phase.Fill;deadline=now+18;delay=now+OpenInterval;
                pendingSeats.Clear();
                homePool=null;passUid=visitGoldUid=-1;awaitingOpen=true;openUntil=now+1.5f;
                g.ShowRite(r,-1,null);return;
            }
            return;
        }
        int expected=queue[cursor-1];
        if(awaitingOpen){
            if(!open||panel.Current==null){
                if(now>=openUntil)FinishSweep("任务未打开");
                return;
            }
            awaitingOpen=false;
        }
        if(open&&panel.Current?.uid!=expected){FinishSweep("任务已切换");return;}
        if(phase==Phase.Confirm){
            var list=p.rites;
            for(int i=0;i<list.Count;i++){
                var r=list[i];
                if(r!=null&&r.uid==expected&&r.id==taskId&&r.start&&SeatsSaved(r)){
                    if(open&&panel.slotPopsRunning)break;
                    EndTask(g,null);return;
                }
            }
            if(now>deadline)FinishSweep("请检查"+names[taskId]+"执行状态");
            return;
        }
        if(now>deadline){FinishSweep("超时，已停止");return;}
        if(!open){FinishSweep("任务窗口已关");return;}
        if(panel.slotPopsRunning||panel.Slots==null||panel.Slots.Count==0)return;
        var rite=panel.Current;
        if(rite.id!=taskId||!Eligible(rite)){FinishSweep("任务状态已变");return;}
        if(taskId==5000001){
            var state=HomeStep(g,panel,rite);
            if(state==HomeState.Changed)FinishSweep("请检查人选");
            else if(state==HomeState.Done||state==HomeState.Unavailable)
                SubmitStaffed(g,panel,rite);
            return;
        }
        FillStep(g,panel,rite);
    }
    [HideFromIl2Cpp]
    static bool Ready(G g,Card card){
        if(!CardExtensions.IsCurrentHandCard(card)){
            for(int bag=0;bag<4;bag++){
                // HandOrder may display newly acquired cards outside their saved bag.
                var displayed=AppDomain.CurrentDomain.GetData("local.sultan.handorder.displayBag") as Func<Card,int>;
                int index=bag==0?(displayed?.Invoke(card)??card.bag):0;
                if(index<0||index>3||index==Common.Player.BagIndex)continue;
                g.GetBagToggle(index).isOn=true;
                return false;
            }
            return false;
        }
        if(!card.gameObject){g.NeedUpdateHandCards=true;return false;}
        var cc=CC.SafeGetController(card);
        return cc&&cc.slot==null&&cc.card?.uid==card.uid;
    }
    [HideFromIl2Cpp]
    void FillStep(G g,P panel,Rite rite){
        var slots=new Dictionary<int,S>();
        for(int i=0;i<panel.Slots.Count;i++){
            var s=panel.Slots[i];
            if(s&&s.Slot!=null)slots[s.Index+1]=s;
        }
        bool Empty(int k)=>slots.TryGetValue(k,out var s)&&s.Current==null&&At(rite,k)==null;
        bool Usable(int k)=>slots.TryGetValue(k,out var s)&&s.gameObject.activeInHierarchy&&!s.Slot.is_enemy&&!s.Slot.open_adsorb;
        prices.TryGetValue(taskId,out var price);
        if(PassId(taskId)!=0){
            var pass=PreparePass(g,panel,rite,true);
            if(pass==PassState.Wait)return;
            if(pass==PassState.NoStaff){EndTask(g,"无人可派");return;}
            if(pass==PassState.Blocked){EndTask(g,PassName(taskId)+"不可用");return;}
            if(pass==PassState.Absent&&(!allowVisitGold||visitGoldUid>=0)){
                EndTask(g,UsePass(taskId)?"未找到"+PassName(taskId):"已关闭用卡");return;
            }
            if(pass==PassState.Occupied){
                var placed=slots[price.slot].Current??At(rite,price.slot);
                if(!allowVisitGold||visitGoldUid<0||placed?.id!=2000029||placed.uid!=visitGoldUid){
                    EndTask(g,"保留手动付款");return;
                }
            }
        }
        bool pay=price.amount>0&&Empty(price.slot);
        if(pay&&PassId(taskId)!=0&&(!allowVisitGold||passUid>=0||visitGoldUid>=0)){
            EndTask(g,"请检查付款槽");return;
        }
        if(price.amount>0&&!slots.ContainsKey(price.slot)){EndTask(g,"缺少支付槽");return;}
        if(pay&&!Usable(price.slot)){EndTask(g,"支付槽不可用");return;}
        if(!pay&&price.amount>0){
            var paid=slots[price.slot].Current??At(rite,price.slot);
            if(paid?.id==2000029&&paid.count!=price.amount){EndTask(g,"已有手动金额");return;}
        }
        var people=taskId==5000136?Array.Empty<int>():seats[taskId];
        foreach(var pair in slots){
            var s=pair.Value;
            if(Empty(pair.Key)&&!s.Slot.is_empty&&pair.Key!=price.slot&&!people.Contains(pair.Key)){
                EndTask(g,"缺少预置卡或道具");return;
            }
        }
        var todo=people.Where(k=>Empty(k)&&Usable(k)).OrderBy(k=>slots[k].transform.position.x).ThenBy(k=>k).ToList();
        bool needPeople=todo.Count!=0;
        var hand=new List<Card>();
        var cards=Common.Player.cards;
        for(int i=0,n=pay||needPeople?cards.Count:0;i<n;i++){
            var c=cards[i];
            if(c==null||(!(pay&&c.id==2000029)&&!(needPeople&&CardExtensions.IsChar(c)))||
                !CardExtensions.IsHandCard(c))continue;
            if(c.gameObject){
                var ctl=CC.SafeGetController(c);
                if(ctl&&ctl.slot!=null)continue;
            }
            hand.Add(c);
        }
        Card coins=null;
        if(pay){
            coins=hand.Where(c=>c.id==2000029&&c.count>=price.amount)
                      .OrderBy(c=>c.count).FirstOrDefault(c=>slots[price.slot].IsCardSatisified(c));
            if(coins==null){EndTask(g,"金币不足或未合堆");return;}
        }
        var pool=needPeople?RankPeople(rite,hand):new List<Card>();
        var choices=todo.ToDictionary(k=>k,k=>pool.Where(c=>slots[k].IsCardSatisified(c)).Select(c=>c.uid).ToList());
        bool Required(int k)=>!slots[k].Slot.is_empty||slots[k].Slot.is_key!=0;
        var needed=todo.Where(Required).Select(k=>choices[k]).ToList();
        var used=new HashSet<int>();
        if(Capacity(needed,used)<needed.Count){EndTask(g,"缺合格人选");return;}
        Card Seated(int k)=>slots.TryGetValue(k,out var seat)?seat.Current??At(rite,k):At(rite,k);
        var plan=PlanRoles(taskId,todo,pool,choices,Required,Seated);
        if(taskId==5006685){
            var guard=Seated(4);
            if(guard==null&&plan!=null&&plan.TryGetValue(4,out int uid))guard=pool.First(c=>c.uid==uid);
            var item=Seated(5);
            int dice=guard==null?0:CardExtensions.GetTag(guard,"social",false)+CardExtensions.GetTag(guard,"conceal",false);
            if(item!=null)dice+=2*CardExtensions.GetTag(item,"social",false);
            if(dice<2){EndTask(g,"善后骰不足");return;}
        }
        foreach(int k in todo){
            int best=-1,max=-1;
            if(plan!=null){
                if(!plan.TryGetValue(k,out best))continue;
            }else{
                var rest=todo.Where(j=>j!=k).Select(j=>choices[j]).ToList();
                var must=todo.Where(j=>j!=k&&Required(j)).Select(j=>choices[j]).ToList();
                foreach(int id in choices[k]){
                    used.Add(id);
                    int n=Capacity(must,used)==must.Count?Capacity(rest,used):-1;
                    used.Remove(id);
                    if(n>max){max=n;best=id;}
                    if(n==rest.Count)break;
                }
            }
            if(best<0)continue;
            var c=pool.First(x=>x.uid==best);
            if(!Ready(g,c))return;
            var s=slots[k];
            if(!Empty(k)||!s.IsCardSatisified(c))return;
            s.DropCard(CC.SafeGetController(c));
            if(s.Current?.uid!=c.uid){FinishSweep("请检查人选");return;}
            delay=Time.unscaledTime+StepInterval;return;
        }
        if(people.Any(k=>!slots.ContainsKey(k)||(Empty(k)&&Required(k)))){
            EndTask(g,"人物槽未就绪");return;
        }
        if(taskId==5001001||taskId==5000133){
            SubmitStaffed(g,panel,rite);return;
        }
        if(pay){
            if(!Ready(g,coins))return;
            var slot=slots[price.slot];
            if(!Empty(price.slot)||!slot.IsCardSatisified(coins))return;
            var cc=CC.SafeGetController(coins);
            var exact=coins.count==price.amount?coins:cc.CardSplit(price.amount);
            if(exact==null||exact.id!=2000029||exact.count!=price.amount||!exact.gameObject||
               !slot.IsCardSatisified(exact)){FinishSweep("请检查金币");return;}
            var purse=CC.SafeGetController(exact);
            if(!purse||purse.slot!=null||purse.card?.uid!=exact.uid){FinishSweep("请检查金币");return;}
            slot.DropCard(purse);
            if(slot.Current?.uid!=exact.uid||slot.Current.count!=price.amount){FinishSweep("请检查金币");return;}
            if(PassId(taskId)!=0)visitGoldUid=exact.uid;
            paidGold+=price.amount;delay=Time.unscaledTime+StepInterval;return;
        }
        if(!panel.CheckConfirm()){EndTask(g,"启动条件未满足");return;}
        phase=Phase.Confirm;deadline=Time.unscaledTime+6;delay=Time.unscaledTime+StepInterval;
        panel.OnConfirm();
    }
}

// Copyright (C) 2026 xclqnsss
// SPDX-License-Identifier: GPL-3.0-only
extern alias gameplay;
using System;
using System.Linq;
using System.Text.Json;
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
using Key = UnityEngine.InputSystem.Key;
using GameInputAsset = UnityEngine.InputSystem.InputActionAsset;
using GameInputMap = UnityEngine.InputSystem.InputActionMap;
using GameInputBinding = UnityEngine.InputSystem.InputBinding;
using Rebind = UnityEngine.InputSystem.InputActionRebindingExtensions;
using Inputs = UnityEngine.InputSystem.InputSystem;
using InputEventPtr = UnityEngine.InputSystem.LowLevel.InputEventPtr;
using InputDevice = UnityEngine.InputSystem.InputDevice;
using EscapeListener = Il2CppSystem.Action<UnityEngine.InputSystem.LowLevel.InputEventPtr,UnityEngine.InputSystem.InputDevice>;

[BepInPlugin("local.sultan.daily","Daily Steward","1.11.50")]
public class Steward : BasePlugin {
    internal static Steward Self;
    internal static ConfigEntry<bool> confirm,filter,fastBath,fastHome,fastBooks,fastCourt,fastFacilities;
    internal static ConfigEntry<bool> fastJobs,fastThought,remindMadness,remindSuspicion;
    internal static ConfigEntry<int> thoughtMode;
    internal static ConfigEntry<string> ledgerPosition,unequipLocks;
    internal static ConfigEntry<string> shortcuts;
    public override void Load(){
        Self=this;
        try{RemoveStagedCopies(Paths.BepInExRootPath);}
        catch(Exception e){Log.LogWarning("Workshop cleanup skipped: "+e.Message);}
        ledgerPosition=Config.Bind("Layout","LedgerPosition","28,218","今日事务距画布左上角的位置，拖动标题后保存。");
        unequipLocks=Config.Bind("Daily","UnequipLocks","","双击人物手牌可锁定或解锁装备。全队穿装和一键卸装都跳过锁定人物，手动换装照常。");
        Board.LoadUnequipLocks(unequipLocks.Value);
        shortcuts=Config.Bind("Hotkeys","KeyboardOverrides","","原版键盘自定义项。留空保持原键位，可在今日事务 → 设置 → 快捷键中修改或还原。");
        confirm=Config.Bind("Daily","ConfirmEndTurn",true,"有未办事务时，在原版时钟动作开始前确认。");
        filter=Config.Bind("Daily","FilterUnavailable",true,"过回合时忽略人手不足的任务，排除人物视为保留。");
        remindMadness=Config.Bind("Daily","RemindMadness",true,"将手中空闲的疯狂合并为一条待办，过回合时也提醒。不会自动消除。");
        remindSuspicion=Config.Bind("Daily","RemindSuspicion",true,"提醒手中苏丹的猜忌，显示最短剩余天数。不会自动重置。");
        fastBath=Config.Bind("Daily","FastBath",true,"浴场使用快速结算显示。");
        fastHome=Config.Bind("Daily","FastHome",true,"治理家业使用快速结算显示。");
        fastBooks=Config.Bind("Daily","FastBooks",true,"书店、淘书和学会藏书室快速结算，保留特殊事件和徽章升级剧情。");
        fastCourt=Config.Bind("Daily","FastCourt",true,"快进普通上朝、情报、魅力护符、贝姬领赏、哈桑灵感和例行休朝通知。群龙无首、特殊剧情和掷骰仍由玩家处理。");
        fastFacilities=Config.Bind("Daily","FastFacilities",true,"天文台和挂毯长廊的每周普通结算快进至最后的对勾，保留建造和特殊剧情。");
        fastJobs=Config.Bind("Daily","FastJobs",true,"皇家图书馆、在宴会上演出、宫廷事务、出卖苦力、黑吃黑、酒馆拳斗和狩猎游戏自动掷骰并接受原结果，停在最后的对勾。不加金、不重投。");
        fastThought=Config.Bind("Daily","FastThought",true,"俺寻思的小气泡和普通结果自动继续，选项、掷骰和确认留给玩家。");
        thoughtMode=Config.Bind("Daily","ThoughtMode",-1,"自动俺寻思。-1 跟随当前存档，0 全关，1 只开金币，2 只开情报，3 两项都开。");
        AddComponent<BoardDriver>();
        AppDomain.CurrentDomain.SetData("local.sultan.daily.unequipLocked",new Func<Player,Card,bool>(Board.UnequipLocked));
        AppDomain.CurrentDomain.SetData("local.sultan.daily.slotScore",new Func<Rite,int,Func<Card,int>>(Board.SlotScore));
        AppDomain.CurrentDomain.SetData("local.sultan.daily.gearGains",new Func<G,int,List<Card>,Dictionary<IntPtr,int>,bool>(Board.GearGains));
        ThoughtHooks.Install();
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

// Keep the IL2CPP surface limited to Unity messages. C# local functions on
// Board can have compiler-generated by-ref closure parameters with no native type.
public class BoardDriver : MonoBehaviour {
    readonly Board board=new Board();
    public BoardDriver(IntPtr ptr):base(ptr){}
    public void Update()=>board.Update();
    public void LateUpdate()=>board.LateUpdate();
    public void OnDestroy()=>board.OnDestroy();
}

public partial class Board {
    static readonly Dictionary<int,string> names=new(){
        {5001025,"消除罪证"},{5000009,"消除妻子不满"},
        {5002006,"书店买书"},{5001501,"浴场打探"},{5000001,"治理家业"},
        {5000133,"黄金鸟看守"},{5000132,"建黄金鸟屋"},{5006009,"购买黄金鸟"},
        {5002036,"城外淘书"},{5002037,"上城淘书"},{5002038,"黑街淘书"},
        {5000060,"扩建热气球场"},{5000135,"热气球升降场"},{5001001,"派人上朝"},
        {5000134,"鳄鱼池"},{5000136,"黄金猫爬架"},{5000789,"纺织教室"},
        {5004001,"探索黑街"},{5003025,"酒馆拳斗"},{5008123,"冒险者酒吧"},
        {5006677,"苗圃"},{5006685,"造币"},{5000140,"群星的研究"},
        {5003020,"宫廷事务"},{5003022,"出卖苦力"},{5003024,"黑吃黑"},{5003026,"狩猎游戏"},
        {5003021,"皇家图书馆"},{5003023,"在宴会上演出"}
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
    readonly HashSet<int> overrides=new(),reminderOnly=new();
    const int MerchantVisit=5000056;
    static string Prefs=>System.IO.Path.Combine(BepInEx.Paths.ConfigPath,"DailySteward.tasks.txt");
    [HideFromIl2Cpp]
    // Old positive pins on these events meant “show”. Keep them visible after
    // promotion to built-ins. Only a new negative entry opts out of reminders.
    static int ReminderKey(int id)=>id==MerchantVisit||(id is >=5003020 and <=5003026 && id!=5003025)?-id:id;
    [HideFromIl2Cpp]
    static bool DefaultReminder(int id)=>id==MerchantVisit||names.ContainsKey(id);
    [HideFromIl2Cpp]
    bool Tracked(int id)=>reminderOnly.Contains(id)||
        (!off.Contains(id)&&(DefaultReminder(id)^overrides.Contains(ReminderKey(id))));
    [HideFromIl2Cpp]
    bool SweepEnabled(int id)=>id!=MerchantVisit&&!reminderOnly.Contains(id)&&Tracked(id);
    [HideFromIl2Cpp]
    void LoadPins(){
        overrides.Clear();reminderOnly.Clear();
        if(!System.IO.File.Exists(Prefs))return;
        foreach(var line in System.IO.File.ReadAllLines(Prefs)){
            if(line.StartsWith("only:",StringComparison.Ordinal)&&int.TryParse(line.Substring(5),out int job)&&priority.Contains(job))
                reminderOnly.Add(job);
            else if(int.TryParse(line,out int id)&&id!=0&&id!=int.MinValue&&ReminderKey(Math.Abs(id))==id)
                overrides.Add(id);
        }
    }
    // A manual pin must never enable automatic dispatch or purchases.
    // Null restores the normal behavior of the switch in the sweep menu.
    [HideFromIl2Cpp]
    void SetPin(int id,bool? show){
        var next=new HashSet<int>(overrides);
        var only=new HashSet<int>(reminderOnly);
        int key=ReminderKey(id);
        if(show.HasValue&&show.Value!=DefaultReminder(id))next.Add(key);else next.Remove(key);
        if(show==true&&priority.Contains(id))only.Add(id);else only.Remove(id);
        if(next.SetEquals(overrides)&&only.SetEquals(reminderOnly))return;
        System.IO.File.WriteAllLines(Prefs,next.OrderBy(x=>x).Select(x=>x.ToString())
            .Concat(only.OrderBy(x=>x).Select(x=>"only:"+x)));
        overrides.Clear();overrides.UnionWith(next);
        reminderOnly.Clear();reminderOnly.UnionWith(only);
    }
    [HideFromIl2Cpp]
    void Toggle(){
        var g=G.Inst;
        if(!g||!g.HasRitePanelShow()||modal.activeSelf)return;
        var r=g.ritePanel.Current;if(r==null||r.id<=0)return;
        SetPin(r.id,!Tracked(r.id));
        page=0;refresh=0;
    }
    TMP_FontAsset font;
    Text title,actionText;
    const float Left=28,Top=218,PanelWidth=264,ContentWidth=240,RowHeight=28;
    static readonly Color brass=new Color(.73f,.56f,.28f,.88f),ivory=new Color(1f,.93f,.75f);
    static readonly Color shade=new Color(.042f,.067f,.062f,.925f),jade=new Color(.047f,.147f,.135f,.97f);
    Text remaining,settingsLabel,sudanReset,suspicionReset;
    float sudanMessageUntil,suspicionMessageUntil;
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
        LoadPins();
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
        {5006677,new[]{1}},{5006685,new[]{1,2,4}},{5000140,new[]{2,3}},
        // 俺寻思 loot 6000501/6000502. Only s1 is a person. Leave s2 to the player.
        {5003020,new[]{1}},{5003022,new[]{1}},{5003024,new[]{1}},{5003026,new[]{1}},
        {5003021,new[]{1}},{5003023,new[]{1}}
    };
    static readonly HashSet<int> unknown=new();
    // A legal character may be consumed instead of joining the party. Use
    // the same ally positions for the tracker, the initial plan and retries.
    static bool PartySeat(int id,int k)=>id switch {
        ShadowTemple=>k is 3 or 4 or 5,
        Privilege=>k is 2 or 3 or 4 or 7 or 8 or 9,
        5000669 or 5000682=>k is 1 or 2,
        5004910=>k is 1 or 2 or 3,
        5002517=>k is 2 or 3,
        _=>true
    };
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
                if(Regex.IsMatch(cond,@"""type""\s*:\s*""char""")){
                    int k=int.Parse(parts[i]);
                    if(PartySeat(id,k))found.Add(k);
                }
                else if(!Regex.IsMatch(cond,@"""type""\s*:\s*""(?:item|sudan)"""))return null;
            }
            return seats[id]=found.ToArray();
        }catch(Exception ex){Steward.Self.Log.LogWarning(ex.Message);return null;}
    }
    [HideFromIl2Cpp]
    static string Staffing(Rite r){
        if(r.id==5006685&&At(r,4)==null&&MintPair(At(r,1),At(r,2)))return "2/2";
        var indices=SeatsFor(r.id);
        if(indices==null)return "?/?";
        if(indices.Length==0)return "";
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
    void CardReminder(Player p,List<(string,bool,string)> rows,int id,int cardId,int count,Availability available){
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
    List<(string name,bool done,string staff)> Read(Player p,Availability available=null){
        var result=new List<(string,bool,string)>();
        int evidence=0,complaints=0;
        bool warn=Steward.remindMadness.Value,warnSuspicion=Steward.remindSuspicion.Value;
        List<Card> statuses=null;
        if(available!=null){
            evidence=available.evidence;complaints=available.complaints;
            statuses=available.statuses;
        }
        else if(Tracked(5001025)||Tracked(5000009)||warn||warnSuspicion){
            var hand=p.cards;
            int length=hand?.Count??0;
            for(int i=0;i<length;i++){
                var c=hand[i];if(c==null)continue;
                int id=c.id;
                if((id==MadnessId&&warn)||(id==TimedSuspicion&&warnSuspicion)){
                    (statuses??=new List<Card>()).Add(c);continue;
                }
                if((id!=2000558&&id!=2000083)||!CardExtensions.IsHandCard(c))continue;
                if(id==2000558)evidence+=Math.Max(1,c.count);
                else complaints+=Math.Max(1,c.count);
            }
        }
        // A hand status needs no staff and is never a sweep job. Reuse the
        // existing hand pass and check reservations only if a stack was found.
        if(statuses!=null){
            try{
                FilterFreeStatuses(G.Inst,p,statuses,available==null);
                long madness=0,suspicion=0;
                int days=SuspicionDays;
                foreach(var c in statuses){
                    if(warn&&c.id==MadnessId)madness+=c.count;
                    if(warnSuspicion&&c.id==TimedSuspicion&&c.life>=0){
                        suspicion+=c.count;
                        days=Math.Min(days,Math.Max(0,SuspicionDays-c.life));
                    }
                }
                if(suspicion>0)result.Add((suspicion==1?"苏丹的猜忌":"苏丹的猜忌 ×"+suspicion,false,days+"天"));
                if(madness>0)result.Add(("疯狂 ×"+madness,false,""));
            }catch(Exception ex){Steward.Self.Log.LogWarning("Hand status reminder: "+ex.Message);}
        }
        CardReminder(p,result,5001025,2000558,evidence,available);
        CardReminder(p,result,5000009,2000083,complaints,available);
        var rites=p.rites;
        bool merchantShown=false;
        for(int i=0;i<rites.Count;i++){
            var r=rites[i];if(r==null||r.id==5001025||r.id==5000009||!Tracked(r.id)||r.IsCleaned||!r.is_show)continue;
            if(HouseClosedDays(p,r.id)>0)continue;
            // The game preloads the lease and merchant while this one-day shop is
            // still hidden. Shopping needs no staff and must not enter the sweep.
            if(r.id==MerchantVisit){
                if(!r.start&&!merchantShown){
                    result.Insert(0,("异国商人来了",false,""));
                    merchantShown=true;
                }
                continue;
            }
            if(!names.TryGetValue(r.id,out var name)){
                name=System.Text.RegularExpressions.Regex.Replace(r.data?.name??"","<[^>]*>","").Trim();
                if(name.Length==0)name=r.id.ToString();
                if(name.Length>7)name=name.Substring(0,6)+"…";
            }
            bool done=r.start;
            if(r.id==5001001){
                var cards=r.cards;
                // The audience checks the entire table, including the delegate.
                // At three slanders the suspicion branch runs before a normal tie.
                int against=0;
                for(int j=0,n=cards?.Count??0;j<n;j++){
                    var c=cards[j];
                    if(c!=null)against-=NetSupport(c);
                }
                if(against<0)continue;
                if(against==0){
                    var slander=At(r,1);
                    if(slander==null||slander.id!=2000168||slander.count<3)continue;
                }
                string risk=against>0?"反对多"+against:"平票谗言满";
                name="上朝 <color=#FF9966>"+risk+"</color>";
                done=r.start&&cards.Count>=5&&cards[4]!=null&&CardExtensions.IsChar(cards[4]);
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
        public List<Card> statuses;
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
                    if((c.id==MadnessId&&Steward.remindMadness.Value)||(c.id==TimedSuspicion&&Steward.remindSuspicion.Value))
                        (statuses??=new List<Card>()).Add(c);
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
            reviewStaff[i].text=entry.staff;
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
        if(ready&&root&&!failed)TickShortcuts();
        float now=Time.unscaledTime;
        if(failed)return;
        if(ready&&root&&now>=nextThoughtCheck)TickThought(now);
        try{
            if(grantView!=null)TickGrantView(now);
            if(dressPending)TickPendingDress(now);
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
            // The button already shows progress. Rebuild the ledger after the
            // last drop, instead of walking the whole inventory between cards.
            if(homePending)return;
            if(!homePending&&!running)homePool=null;
            if(!repaint&&now<refresh)return;
            if(g.riteSettling||(g.riteResultPanel&&g.riteResultPanel.isActiveAndEnabled)){
                box.SetActive(false);return;
            }
            var rows=Read(Common.Player);
            bool open=g.HasRitePanelShow()&&g.ritePanel.Current!=null;
            box.SetActive(rows.Count>0||open||running||now<summaryUntil||g.HasSudanCard()||HasHandStatus(Common.Player));
            if((sudanMessageUntil>0||suspicionMessageUntil>0)&&advancedMenu.activeInHierarchy)
                RefreshDeadlineCaptions(false);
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
            if(Time.unscaledTime>until)actionText.text=open&&g.ritePanel.Current.id==5006680?"主角手选":"一键上人";
        }catch(Exception e){
            running=homePending=dressPending=false;homePool=null;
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
        5001501=>10,5002036 or 5002037=>12,5002038=>14,_=>0
    };
    // These are dice counts for deciding whether to repeat a manual lineup.
    // The fallback never caps scores. Sweep keeps its own ranking in RankPeople.
    [HideFromIl2Cpp]
    static int RecallGoal(int task)=>task switch {
        5000001=>10,5002006=>8,_=>Goal(task)
    };
    [HideFromIl2Cpp]
    static string[] HintStats(Rite rite){
        // Use the actual roll for known daily jobs, even with a translated or missing hint.
        switch(rite.id){
            case 5000001:case 5002006:return new[]{"wisdom","social"};
            case 5001501:case 5002037:return new[]{"charm","social"};
            case 5002036:return new[]{"wisdom","survival"};
            case 5002038:return new[]{"battle","physique"};
            case 5003020:return new[]{"social"};
            case 5003021:return new[]{"wisdom"};
            case 5003022:return new[]{"physique"};
            case 5003023:return new[]{"charm"};
            case 5003024:return new[]{"conceal"};
            case 5003025:return new[]{"battle"};
            case 5003026:return new[]{"survival"};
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
        // Sweep ranks bookshop visitors by their full Wisdom + Social roll.
        if(rite.id==5002006)return eligible.OrderByDescending(HouseScore).ThenBy(c=>c.uid).ToList();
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
    // Sweep and the manual fallback both use the full Wisdom + Social total.
    // Only one candidate can be taken by the opposite slot,
    // so the top two legal cards per side cover every optimal assignment.
    [HideFromIl2Cpp]
    static (int seat,Card person,Card partner) NextHouse(List<Card> pool,Card left,Card right,
        Func<Card,bool> fitsLeft,Func<Card,bool> fitsRight,Dictionary<int,int> previous=null){
        if(left!=null&&right!=null)return (0,null,null);
        int leftUid=left?.uid??0,rightUid=right?.uid??0;
        var people=pool.Where(c=>c.uid!=leftUid&&c.uid!=rightUid).Select(c=>{
            int oldL=UsedBefore(previous,1,c),oldR=UsedBefore(previous,2,c);
            int familiar=oldL+oldR>0?3:0;
            return (c,uid:c.uid,score:HouseScore(c),l:familiar+oldL,r:familiar+oldR);
        }).ToArray();
        var leads=people.OrderByDescending(x=>x.score).ThenByDescending(x=>x.l).ThenBy(x=>x.uid)
            .Where(x=>fitsLeft(x.c)).Take(left!=null?0:right!=null?1:2).ToArray();
        var aides=people.OrderByDescending(x=>x.score).ThenByDescending(x=>x.r).ThenBy(x=>x.uid)
            .Where(x=>fitsRight(x.c)).Take(right!=null?0:left!=null?1:2).ToArray();
        (int seat,Card person,Card partner) best=(0,null,null);
        (int,int,int,int) bestKey=default;
        void Try(int seat,Card first,int uid,int score,int matches,Card partner=null,int other=0){
            if((left!=null||right!=null)&&score<=0)return;
            var key=(-score,-matches,uid,other);
            if(best.person!=null&&key.CompareTo(bestKey)>=0)return;
            bestKey=key;best=(seat,first,partner);
        }
        foreach(var x in leads){
            Try(1,x.c,x.uid,x.score,x.l);
            if(x.score>0)foreach(var y in aides)if(y.score>0&&x.uid!=y.uid)
                Try(1,x.c,x.uid,x.score+y.score,x.l+y.r,y.c,y.uid);
        }
        foreach(var y in aides)Try(2,y.c,y.uid,y.score,y.r);
        return best;
    }
    [HideFromIl2Cpp]
    static int UsedBefore(Dictionary<int,int> previous,int seat,Card c)=>
        c!=null&&previous!=null&&previous.TryGetValue(seat,out int id)&&id==c.id?1:0;
    // Extract positive, explicitly numbered dice terms from the same rite files
    // that supply the slot definitions. A repeated result threshold isn't another test.
    static readonly Dictionary<int,Dictionary<int,string[]>> roleCache=new();
    const int StarContract=5000579,StarMinimum=20,Muster=5010009;
    const int Privilege=5010044,PrivilegeMin=25;
    // These rolls use a shared stat + inspiration without "s1." in the
    // expression. Only the fixed author in s1 is a character. All other
    // slots hold materials, payment or clues and are never equipment targets.
    [HideFromIl2Cpp]
    static (int author,string stat) InspirationRole(int id)=>id switch {
        5000100=>(2000019,"wisdom"), // 珠宝设计
        5000105=>(2000460,"charm"),  // 爱情诗
        5000106=>(2000460,"wisdom"), // 史诗
        5000107=>(2000460,"conceal"),// 讽刺诗
        5000108=>(2000460,"magic"),  // 预言诗
        _=>default
    };
    [HideFromIl2Cpp]
    static Dictionary<int,string[]> RoleStats(int id){
        if(roleCache.TryGetValue(id,out var cached))return cached;
        var roles=new Dictionary<int,string[]>();
        roleCache[id]=roles;
        var craft=InspirationRole(id);
        if(craft.author!=0){
            roles[1]=new[]{craft.stat,"inspiration"};
            return roles;
        }
        // The contract's opening condition uses f: on s3+s4. Its r1: roll
        // only counts the barrier, including the optional consumable in s8.
        if(id==StarContract){
            roles[3]=new[]{"physique","charm"};
            roles[4]=new[]{"magic","charm"};
            roles[5]=roles[6]=roles[7]=roles[8]=new[]{"magic"};
            return roles;
        }
        // Two independent fixed checks in open_conditions, not dice rolls.
        if(id==Privilege){
            roles[2]=roles[3]=roles[4]=roles[5]=roles[7]=roles[8]=roles[9]=roles[10]=new[]{"social","charm"};
            return roles;
        }
        if(id==5006685){
            roles[1]=roles[2]=new[]{"wisdom","physique"};
            roles[4]=new[]{"social","conceal"};
            return roles;
        }
        if(id==Muster){
            roles[15]=new[]{"conceal","survival"};
            roles[16]=new[]{"charm"};
            return roles;
        }
        if(id==5000001||id==5002006||id==5001001||id==5000133||Goal(id)>0)return roles;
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
    // Preserve both saved and in-panel occupants. Only positions 3..7 take
    // people. A valid pair takes priority over any number of barrier dice.
    [HideFromIl2Cpp]
    static Dictionary<int,int> PlanContract(List<Card> pool,Dictionary<int,List<int>> choices,Func<int,Card> seated,
        Dictionary<int,int> previous=null){
        var roles=RoleStats(StarContract);
        var fixedIds=new HashSet<int>();
        var seats=new Card[8];
        for(int k=3;k<=7;k++){
            seats[k]=seated(k);
            if(seats[k]!=null)fixedIds.Add(seats[k].uid);
        }
        var free=pool.Where(c=>c.uid>0&&!fixedIds.Contains(c.uid)).ToDictionary(c=>c.uid);
        var cost=free.ToDictionary(x=>x.Key,x=>stats.Sum(t=>CardExtensions.GetTag(x.Value,t,false)));
        int Recall(int k,int uid)=>uid>0&&previous!=null&&free.TryGetValue(uid,out var c)?UsedBefore(previous,k,c):0;
        List<(int uid,int points,int cost)> Options(int k){
            var list=new List<(int uid,int points,int cost)>();
            int Score(Card c)=>roles[k].Sum(t=>CardExtensions.GetTag(c,t,false));
            if(seats[k]!=null){
                list.Add((seats[k].uid,Score(seats[k]),0));
                return list;
            }
            if(choices.TryGetValue(k,out var allowed)){
                foreach(int id in allowed){
                    if(!free.TryGetValue(id,out var c))continue;
                    int points=Score(c);
                    if(k<=5||points>0)list.Add((id,points,cost[id]));
                }
            }
            // Only four other people can block a barrier candidate. For the
            // opening pair keep every option, including cheaper qualifying pairs.
            if(k>=5)list=list.OrderByDescending(x=>Recall(k,x.uid)).ThenByDescending(x=>x.points).ThenBy(x=>x.cost).ThenBy(x=>x.uid).Take(5).ToList();
            if(k>=6)list.Add((0,0,0));
            return list;
        }
        var vessels=Options(3);var hosts=Options(4);
        var first=Options(5);var second=Options(6);var third=Options(7);
        var guards=new List<(int a,int b,int c,int power,int cost,int matches)>();
        foreach(var a in first)foreach(var b in second)foreach(var c in third){
            if(a.uid==b.uid||a.uid==c.uid||b.uid!=0&&b.uid==c.uid)continue;
            guards.Add((a.uid,b.uid,c.uid,a.points+b.points+c.points,a.cost+b.cost+c.cost,
                Recall(5,a.uid)+Recall(6,b.uid)+Recall(7,c.uid)));
        }
        var ranked=guards.OrderByDescending(x=>x.matches).ThenByDescending(x=>x.power).ThenBy(x=>x.cost).ToList();
        var plan=new Dictionary<int,int>();
        var best=(int.MinValue,int.MinValue,int.MinValue,int.MinValue,int.MinValue);
        foreach(var v in vessels)foreach(var h in hosts){
            if(v.uid==h.uid)continue;
            foreach(var team in ranked){
                if(team.a==v.uid||team.b==v.uid||team.c==v.uid||
                   team.a==h.uid||team.b==h.uid||team.c==h.uid)continue;
                int gate=v.points+h.points;
                var merit=(Math.Min(gate,StarMinimum),Recall(3,v.uid)+Recall(4,h.uid)+team.matches,
                    team.power,-(v.cost+h.cost+team.cost),gate);
                if(merit.CompareTo(best)>0){
                    best=merit;
                    plan.Clear();
                    void Add(int k,int uid){if(uid>0&&seats[k]==null)plan[k]=uid;}
                    Add(3,v.uid);Add(4,h.uid);Add(5,team.a);Add(6,team.b);Add(7,team.c);
                }
                break;
            }
        }
        return plan;
    }
    // Both orders of the pair trigger the priority settlement. The cover-up
    // roll belongs to normal production; do not reserve a third person here.
    [HideFromIl2Cpp]
    static bool MintPair(Card a,Card b)=>a!=null&&b!=null&&a.uid!=b.uid&&
        ((a.id==2000352&&b.id==2000005)||(a.id==2000005&&b.id==2000352));
    [HideFromIl2Cpp]
    static Dictionary<int,int> PlanMintPair(List<Card> pool,Dictionary<int,List<int>> choices,Func<int,Card> seated,
        Dictionary<int,int> previous=null){
        var artisan=seated(1);var helper=seated(2);var cover=seated(4);
        Card For(int k,int id){
            if(!choices.TryGetValue(k,out var legal))return null;
            return pool.FirstOrDefault(c=>c.id==id&&c.uid!=cover?.uid&&legal.Contains(c.uid));
        }
        bool reversed=previous!=null&&((previous.TryGetValue(1,out int id1)&&id1==2000005)||
            (previous.TryGetValue(2,out int id2)&&id2==2000352));
        foreach(int first in reversed?new[]{2000005,2000352}:new[]{2000352,2000005}){
            var a=artisan??For(1,first);
            var b=helper??For(2,first==2000352?2000005:2000352);
            if(!MintPair(a,b))continue;
            var pair=new Dictionary<int,int>();
            if(artisan==null)pair[1]=a.uid;
            if(helper==null)pair[2]=b.uid;
            return pair;
        }
        return null;
    }
    [HideFromIl2Cpp]
    static Dictionary<int,int> PlanRoles(int task,List<int> keys,List<Card> pool,
        Dictionary<int,List<int>> choices,Func<int,bool> required,Func<int,Card> seated,
        Dictionary<int,int> previous=null){
        if(task==StarContract)return PlanContract(pool,choices,seated,previous);
        bool mint=task==5006685;
        if(mint){
            var pair=PlanMintPair(pool,choices,seated,previous);
            if(pair!=null)return pair;
        }
        var roles=RoleStats(task);
        if(!keys.Any(roles.ContainsKey)&&previous==null)return null;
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
            long benefit=1000000000000L+(required(k)?1000000000000000L:0L);
            // When only two people are free, keep the artisan and the cover-up.
            if(mint&&k==4)benefit+=10000000000000L;
            for(int j=0;j<m;j++){
                var c=pool[j];
                if(!legal.Contains(c.uid)){cost[i,j]=1;continue;}
                int total=stats.Sum(t=>Stat(c,t));
                long score=specific?tags.Sum(t=>Stat(c,t)):0;
                // In mixed checks unknown seats keep the original hint ranking.
                long merit=specific?score*(mint&&k==4?100000000L:10000L)-total:-j;
                // A complete legal assignment outranks a repeat. Match the previous
                // team by seat, so a flexible card cannot steal another role.
                cost[i,j]=-benefit-merit-UsedBefore(previous,k,c)*10000000000L;
            }
        }
        var picked=BestColumns(cost);
        var plan=new Dictionary<int,int>();
        for(int i=0;i<n;i++)if(picked[i]<m)plan[keys[i]]=pool[picked[i]].uid;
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
        bool indexed=!sweep&&SameClickIndex(cards.Count);
        for(int i=0,n=indexed?manualShortlist.Count:cards.Count;i<n;i++){
            var c=indexed?manualShortlist[i]:cards[i];if(c==null)continue;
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
        if(!ReadyForDrop(g,pass)){
            if(!sweep)WaitForVisitCard(pass);
            return PassState.Wait;
        }
        var cc=CC.SafeGetController(pass);
        if(!cc||cc.slot!=null||cc.card?.uid!=pass.uid||panel.Current?.Pointer!=rite.Pointer||
           payment.Current!=null||At(rite,pos)!=null)return PassState.Blocked;
        passUid=pass.uid;
        payment.DropCard(cc);
        if(payment.Current?.uid!=passUid)return PassState.Blocked;
        if(sweep)return PassState.Wait;
        if(rite.id==5002006)BookPaymentGreeting(panel,passUid);
        // A pass may immediately unlock s1. Stay on this frame only if the
        // game has accepted it without a popup or a scene change.
        if(!homePending||panel.Current?.Pointer!=homeRite||panel.slotPopsRunning||
           !g.HasRitePanelShow()||Busy(g)||Common.Player?.Pointer!=homeOwner||
           Common.Player.round!=homeDay||rite.IsCleaned||rite.start&&!rite.data.auto_begin)return PassState.Wait;
        var after=At(rite,pos);
        return after==null||after.uid==passUid?PassState.Seated:PassState.Blocked;
    }
    // Visits use s1. Book hunts use s2, with the shopkeeper already in s1.
    bool homePending;
    float homeCheck,homeTimeout;
    int homeDay,homePlaced;
    IntPtr homeOwner,homeRite;
    List<Card> homePool;
    enum HomeState { Wait,Placed,Done,Unavailable,Changed,Bonus }
    const int CoinId=2000029;
    static bool BookHunt(int id)=>id is 5002036 or 5002037 or 5002038;
    // Keep the people and payment cards together for this click, so a
    // below-target visitor doesn't force another native inventory scan.
    List<Card> manualShortlist;
    int manualCardCount;
    long manualBegin,manualPayAt;
    int manualTicks,manualReused;
    [HideFromIl2Cpp]
    void IndexPrevious(Player player,bool hunt,int visitPass){
        int second=manualLast.TryGetValue(2,out int id)?id:0;
        int first=!hunt&&manualLast.TryGetValue(1,out id)?id:0;
        manualShortlist=new List<Card>();
        var cards=player.cards;
        manualCardCount=cards.Count;
        for(int i=0;i<manualCardCount;i++){
            var c=cards[i];if(c==null)continue;
            int key=c.id;
            if(visitPass!=0||hunt?key==CoinId||key==visitPass||CardExtensions.IsChar(c):
               key==first||key==second||HomeBonusRank(key)!=0)
                manualShortlist.Add(c);
        }
    }
    const int ShadowTemple=5000704;
    Dictionary<int,Card> pendingParty;
    int[] privilegeLayout;
    int homeBonusUid,homeBackBag=-1,homeLeadUid,homeHelperUid,homeGreeting;
    (Card card,Card partner,int seat,int left,int right) homeChoice;
    float homeCardUntil;
    Dictionary<int,int> homePrevious;
    long homePlanTime,homePopTime,homePopSince;
    int homeGreetingsClosed,visitPaymentUid;
    Card visitView;
    float visitViewUntil;
    readonly HashSet<int> visitMissing=new();
    bool SameClickIndex(int count)=>homePending&&manualTicks==1&&manualShortlist!=null&&manualCardCount==count;
    // Ready() requested the native bag switch or hand refresh already.
    // Poll just this card, without rescanning the inventory or retoggling
    // a bag every frame. Recheck live placement and costs when it appears.
    [HideFromIl2Cpp]
    void WaitForVisitCard(Card card){
        visitView=card;visitViewUntil=Time.unscaledTime+(card.id==CoinId?1.5f:.75f);
    }
    // Manual costs, wagers and sweep payments must all yield on a missing
    // coin view. Never split the cached stack: reselect it from the live hand.
    [HideFromIl2Cpp]
    bool PaymentReady(G g,Card coins){
        if(ReadyForDrop(g,coins))return true;
        WaitForVisitCard(coins);
        return false;
    }
    [HideFromIl2Cpp]
    bool WaitingForVisitCard(G g,Rite rite,float now){
        var card=visitView;
        var view=card.gameObject?CC.SafeGetController(card):null;
        if(CardExtensions.IsHandCard(card)&&(!view||view.slot==null)){
            if(view&&view.card?.uid==card.uid&&CardExtensions.IsCurrentHandCard(card)){
                visitView=null;return false;
            }
            if(now<visitViewUntil)return true;
        }
        visitView=null;
        Steward.Self.Log.LogInfo($"Unavailable visit={rite.id} card={card.id} bag={card.bag}");
        if(card.id==CoinId||card.id==PassId(rite.id)){
            // Missing pass is never permission to spend money.
            if(homePending)FinishManual(g,card.id==CoinId?"金币未就绪 · 请重试":"请检查"+PassName(rite.id));
            else EndTask(g,"金币未就绪");
            return true;
        }
        visitMissing.Add(card.uid);homeChoice=default;
        return false;
    }
    static readonly HashSet<(int seat,string text)> bookGreetings=new();
    float homeBonusUntil;
    void ResetHomeBonus(){
        pendingParty=null;privilegeLayout=null;
        homeBonusUid=homeLeadUid=homeHelperUid=homeGreeting=visitPaymentUid=0;
        visitView=null;visitMissing.Clear();
        homeChoice=default;homeCardUntil=0;homePrevious=null;
        homePlanTime=homePopTime=homePopSince=homeGreetingsClosed=0;
        homeBonusUntil=0;homeBackBag=-1;
    }
    [HideFromIl2Cpp]
    static int ShownBookCard(P panel,int key){
        var slots=panel.Slots;
        for(int i=0;slots!=null&&i<slots.Count;i++){
            var slot=slots[i];
            if(slot&&slot.Index+1==key)return slot.Current?.uid??0;
        }
        return 0;
    }
    [HideFromIl2Cpp]
    void BookPaymentGreeting(P panel,int uid){
        visitPaymentUid=uid;
        homeHelperUid=ShownBookCard(panel,5);
        homeGreeting=5;
    }
    // On a book hunt the merchant in s1 responds to the visitor dropped in s2.
    // Arm this only on a successful drop by this run, never on a prefilled seat.
    [HideFromIl2Cpp]
    void HuntGreeting(P panel,int visitor){
        homeLeadUid=ShownBookCard(panel,1);
        homeHelperUid=visitor;
        homeGreeting=1;
    }
    [HideFromIl2Cpp]
    bool HuntVisitorChanged(P panel,Rite rite){
        if(homeHelperUid==0)return false;
        var stored=At(rite,2);
        int shown=ShownBookCard(panel,2);
        return (shown==0?stored?.uid:shown)!=homeHelperUid||stored!=null&&stored.uid!=homeHelperUid;
    }
    // Advance only a known hint from a card just placed, or its bookseller.
    // Leave the game's slot queue, choices and unknown lines untouched.
    void AdvanceHouseGreeting(P panel,Rite rite){
        if(homeGreeting==0||panel.Slots==null)return;
        bool book=rite.id==5002006,temple=rite.id==ShadowTemple,hunt=BookHunt(rite.id);
        bool hint=!hunt&&!book&&rite.id!=5000001;
        if(hunt){
            if(!Steward.fastBooks.Value||homeGreeting!=1||homeHelperUid==0||
               ShownBookCard(panel,2)!=homeHelperUid||HuntVisitorChanged(panel,rite))return;
        }else if(temple){
            if(!homePending||homeRite!=rite.Pointer||pendingParty==null||homeGreeting<3||homeGreeting>5)return;
        }else if(book){
            if(!Steward.fastBooks.Value||!homePending||homeRite!=rite.Pointer||
               (homeGreeting==5&&ShownBookCard(panel,3)!=visitPaymentUid))return;
        }else if(hint){
            if(!homePending||homeRite!=rite.Pointer||homeHelperUid==0)return;
        }else if(!Steward.fastHome.Value)return;
        int uid=homeGreeting==1&&!hint?homeLeadUid:homeHelperUid;
        for(int i=0;i<panel.Slots.Count;i++){
            var seat=panel.Slots[i];
            if(!seat||seat.Index+1!=homeGreeting)continue;
            var c=seat.Current;
            if(c==null||c.uid!=uid||!c.gameObject)return;
            var view=CC.SafeGetController(c);
            if(!view||view.card?.uid!=uid||view.slot?.Pointer!=seat.Pointer||
               !view.Pop||!view.Pop.activeInHierarchy||!view.PopText)return;
            string line=view.PopText.text?.Trim();
            // Never dismiss a magic, death or other risk warning.
            bool known=hunt?c.id==2000199&&(rite.id,line) is
                (5002036,"找！找！找！") or (5002037,"你去和他说。") or (5002038,"快！快！快！"):
                hint?line is "如果有<b><color=white>【情报】</color></b>支持的话，可以多一分胜算。" or
                "如果有【情报】支持的话，可以多一分胜算。":book?bookGreetings.Contains((homeGreeting,line)):homeGreeting==1?
                line is "喵？" or "唔……今天的菜单……" or "招待客人的菜肴都准备好了" or "家里有我照顾，不必担心"
                    or "知道了，去做你要做的事吧" or "放心吧，我了解客人们的喜好" or "我会和客人们好好聊聊的"
                    or "端最好的驼乳来！" or "我会努力的" or "我吗？应该还有更合适的人吧？" or "就交给我吧！" or "正是我擅长之事！":
                line is "喵？" or "都打起精神来，决不能在宴席间犯错" or "有什么需要帮忙的吗？" or "我保证这会是整座城市最精彩的宴会"
                    or "打起精神来，决不能在宴席间犯错" or "我保证每一只银杯都闪闪发光！" or "听您吩咐，大人" or "遵命，大人";
            if(known){
                homeGreeting=0;
                try{view.ClosePop();homeGreetingsClosed++;}
                catch(Exception e){Steward.Self.Log.LogWarning("Slot greeting: "+e.Message);}
            }
            return;
        }
    }
    // The game pays one extra coin for each of these, without spending the card.
    // Prefer the servant so both locations stay available to other events.
    static int HomeBonusRank(int id)=>id switch {2000700=>1,2000364=>2,2000365=>3,_=>0};
    // Match the first applicable settlement_prior row. Only the exact values
    // listed by the game suppress normal earnings. The tent is a separate case.
    [HideFromIl2Cpp]
    static int HouseClosedDays(Player p,int task){
        if(task!=5000001||p==null)return 0;
        int days=PlayerExtensions.GetCounter(p,7000617);
        if(days is >=1 and <=7)return days;
        days=PlayerExtensions.GetCounter(p,7000567);
        if(days is >=1 and <=7)return days;
        days=PlayerExtensions.GetCounter(p,7000195);
        if(days is >=1 and <=7)return days;
        days=PlayerExtensions.GetCounter(p,7000158);
        return days is >=1 and <=3?days:0;
    }
    [HideFromIl2Cpp]
    static bool HomeBonusFree(Card card){
        if(card.uid<=0||card.count!=1||(uint)card.bag>=4||!CardExtensions.IsHandCard(card)||
           CardExtensions.GetTag(card,"consumable",false)>0||CardExtensions.GetTag(card,"lock_22",false)>0)return false;
        var cc=card.gameObject?CC.SafeGetController(card):null;
        if(!HandViewFree(card,cc))return false;
        var rites=Common.Player.rites;
        int uid=card.uid;
        for(int i=0,n=rites.Count;i<n;i++){
            var r=rites[i];if(r==null||r.IsCleaned)continue;
            var used=r.cards;
            for(int j=0,m=used?.Count??0;j<m;j++)if(used[j]?.uid==uid)return false;
        }
        return true;
    }
    [HideFromIl2Cpp]
    HomeState HomeBonus(G g,P panel,Rite rite,S slot,S residence){
        if(!slot||!slot.gameObject.activeInHierarchy||slot.Slot.is_enemy||slot.Slot.open_adsorb||
           !slot.Slot.is_empty||slot.Slot.is_key!=0)return HomeState.Done;
        var current=slot.Current??At(rite,4);
        if(homeBonusUid!=0)return current?.uid==homeBonusUid?HomeState.Bonus:HomeState.Done;
        if(current!=null||At(rite,3)?.id==2000178||(residence&&residence.Current?.id==2000178))return HomeState.Done;
        var p=Common.Player;
        if(HouseClosedDays(p,rite.id)>0)return HomeState.Done;
        Card pick=null;
        var cards=p.cards;
        int best=4;
        bool quick=homePending&&manualShortlist!=null&&cards.Count==manualCardCount;
        for(int i=0,n=quick?manualShortlist.Count:cards.Count;i<n&&best>1;i++){
            var card=quick?manualShortlist[i]:cards[i];if(card==null)continue;
            int rank=HomeBonusRank(card.id);
            if(rank==0||rank>=best||!HomeBonusFree(card)||!slot.IsCardSatisified(card))continue;
            pick=card;best=rank;
        }
        if(pick==null)return HomeState.Done;
        // Allow a short bag switch. An optional item must never stall the sweep.
        float now=Time.unscaledTime;
        if(homeBonusUntil>0&&now>=homeBonusUntil)return HomeState.Done;
        if(homeBonusUntil==0){
            homeBonusUntil=now+.6f;
            if(homePending&&homeBackBag<0&&p.BagIndex!=pick.bag)homeBackBag=p.BagIndex;
        }
        if(!ReadyForDrop(g,pick))return HomeState.Wait;
        var cc=CC.SafeGetController(pick);
        if(panel.Current?.Pointer!=rite.Pointer)return HomeState.Changed;
        if(!cc||cc.slot!=null||cc.card?.uid!=pick.uid||slot.Current!=null||At(rite,4)!=null||
           !CardExtensions.IsHandCard(pick)||!slot.IsCardSatisified(pick))return HomeState.Done;
        int uid=pick.uid;
        slot.DropCard(cc);
        if(slot.Current?.uid!=uid)return HomeState.Done;
        homeBonusUid=uid;
        Steward.Self.Log.LogInfo($"Household s4 card={pick.id} uid={uid}");
        return homePending&&panel.Current?.Pointer==homeRite&&!panel.slotPopsRunning&&
            !Busy(g)&&slot.Current?.uid==uid?HomeState.Bonus:HomeState.Wait;
    }
    // Check the entire saved arrangement before committing either person.
    // An empty saved seat matters too: a qualifying solo worker stays solo.
    [HideFromIl2Cpp]
    static bool RecallHouse(List<Card> pool,Dictionary<int,int> previous,Card left,Card right,
        Func<Card,bool> free,S noble,S helper,out (int seat,Card person,Card partner) next){
        next=default;
        if(previous==null)return false;
        previous.TryGetValue(1,out int leadId);
        previous.TryGetValue(2,out int aideId);
        if(leadId==0&&aideId==0||left!=null&&left.id!=leadId||right!=null&&right.id!=aideId)return false;
        var lead=left;
        if(leadId!=0&&lead==null){
            lead=pool.FirstOrDefault(c=>c.id==leadId&&free(c)&&noble.IsCardSatisified(c));
            if(lead==null)return false;
        }
        var aide=right;
        if(aideId!=0&&aide==null){
            aide=pool.FirstOrDefault(c=>c.id==aideId&&c.uid!=lead?.uid&&free(c)&&helper.IsCardSatisified(c));
            if(aide==null)return false;
        }
        if(HouseScore(lead)+HouseScore(aide)<RecallGoal(5000001))return false;
        if(left==null&&lead!=null)next=(1,lead,right==null?aide:null);
        else if(right==null&&aide!=null)next=(2,aide,null);
        return true;
    }
    [HideFromIl2Cpp]
    HomeState HomeStep(G g,P panel,Rite rite,Dictionary<int,int> previous=null){
        if(panel.slotPopsRunning||panel.Slots==null)return HomeState.Wait;
        bool hunt=BookHunt(rite.id),visit=PassId(rite.id)!=0,single=hunt||visit;
        int primary=hunt?2:1;
        S noble=null,helper=null,residence=null,bonus=null;
        var slots=panel.Slots;
        for(int i=0,n=slots.Count;i<n;i++){
            var s=slots[i];
            if(!s||s.Slot==null)continue;
            int k=s.Index+1;
            if(k==primary)noble=s;
            else if(k==2)helper=s;
            else if(k==3)residence=s;
            else if(k==4)bonus=s;
        }
        if(!noble||(!single&&!helper))return HomeState.Wait;
        bool Empty(S slot)=>slot.Current==null&&At(rite,slot.Index+1)==null;
        var left=noble.Current??At(rite,primary);
        var right=single?null:(helper.Current??At(rite,2));
        if(!single&&(homeLeadUid!=0&&left?.uid!=homeLeadUid||homeHelperUid!=0&&right?.uid!=homeHelperUid))
            return HomeState.Changed;
        HomeState Finish(HomeState state){
            if(rite.id!=5000001||!(left!=null&&CardExtensions.IsChar(left)||right!=null&&CardExtensions.IsChar(right)))return state;
            return HomeBonus(g,panel,rite,bonus,residence);
        }
        if(left!=null&&(single||right!=null))return Finish(HomeState.Done);
        foreach(var s in single?new[]{noble}:new[]{noble,helper}){
            if(!Empty(s))continue;
            if(!s.gameObject.activeInHierarchy)return HomeState.Wait;
            if(s.Slot.is_enemy||s.Slot.open_adsorb)return HomeState.Changed;
        }
        if(!single)previous??=homePrevious??=PreviousCards(Common.Player,panel,rite.id);
        bool Free(Card c){
            if(c==null||c.uid==left?.uid||c.uid==right?.uid||!CardExtensions.IsHandCard(c)||Excluded(c))return false;
            if(single&&visitMissing.Contains(c.uid))return false;
            if(!single&&c.id==2000460&&UsedBefore(previous,1,c)==0&&UsedBefore(previous,2,c)==0)return false;
            var controller=c.gameObject?CC.SafeGetController(c):null;
            return HandViewFree(c,controller);
        }
        S slot=noble;
        Card pick=null,partner=null;
        bool recalled=false;
        // A bag switch can take several frames. Recheck the cached candidate
        // instead of rereading the entire hand, and discard it on any seat edit.
        if(homeChoice.card!=null){
            var cached=homeChoice;
            var target=cached.seat==primary?noble:helper;
            if(cached.left==(left?.uid??0)&&cached.right==(right?.uid??0)&&
               Free(cached.card)&&(left==null&&right==null||HouseScore(cached.card)>0)&&target.IsCardSatisified(cached.card)){
                pick=cached.card;partner=cached.partner;slot=target;
            }else{homeChoice=default;homeCardUntil=0;}
        }
        if(pick==null){
            long planStart=System.Diagnostics.Stopwatch.GetTimestamp();
            if(homePool==null){
                var hand=new List<Card>();
                var cards=Common.Player.cards;
                int n=cards.Count;
                if(!single&&homePending){manualShortlist=new List<Card>();manualCardCount=n;}
                bool indexed=single&&SameClickIndex(n);
                if(indexed)n=manualShortlist.Count;
                int pass=PassId(rite.id);
                for(int i=0;i<n;i++){
                    var c=indexed?manualShortlist[i]:cards[i];if(c==null)continue;
                    if(indexed?c.id!=CoinId&&c.id!=pass:CardExtensions.IsChar(c))hand.Add(c);
                    else if(!single&&homePending&&HomeBonusRank(c.id)!=0)manualShortlist.Add(c);
                }
                homePool=hand;
            }
            if(single){
                var tags=HintStats(rite);
                int goal=RecallGoal(rite.id);
                if(goal>0&&previous!=null&&previous.TryGetValue(primary,out int last)){
                    pick=homePool.FirstOrDefault(c=>c.id==last&&Free(c)&&
                        SumStats(c,tags)>=goal&&noble.IsCardSatisified(c));
                    recalled=pick!=null;
                }
                if(!recalled){
                    // No eight-stat cost, cutoff or sorting on the fallback path.
                    int best=int.MinValue;
                    foreach(var c in homePool){
                        if(!Free(c))continue;
                        int points=SumStats(c,tags);
                        if(points<best||points==best&&pick!=null&&c.uid>=pick.uid||!noble.IsCardSatisified(c))continue;
                        pick=c;best=points;
                    }
                }
            }else{
                (int seat,Card person,Card partner) next=default;
                recalled=homePending&&RecallHouse(homePool,previous,left,right,Free,noble,helper,out next);
                if(recalled&&next.person==null)return Finish(HomeState.Done);
                if(!recalled)next=NextHouse(homePool.Where(Free).ToList(),left,right,
                    c=>noble.IsCardSatisified(c),c=>helper.IsCardSatisified(c),previous);
                slot=next.seat==2?helper:noble;
                pick=next.person;partner=next.partner;
            }
            homePlanTime+=System.Diagnostics.Stopwatch.GetTimestamp()-planStart;
        }
        if(pick==null)return Finish(HomeState.Unavailable);
        if(!ReadyForDrop(g,pick)){
            if(single&&homePending){
                if(!recalled)homeChoice=(pick,null,primary,0,0);
                WaitForVisitCard(pick);
                return HomeState.Wait;
            }
            if(single)return HomeState.Wait;
            if(homeCardUntil==0){
                if(!recalled)homeChoice=(pick,partner,slot.Index+1,left?.uid??0,right?.uid??0);
                homeCardUntil=Time.unscaledTime+.75f;
            }else if(Time.unscaledTime>=homeCardUntil){
                // A stale hand entry has no usable card view. Skip only for
                // this action, never write it to the person's exclusion list.
                Steward.Self.Log.LogInfo($"Unavailable rite={rite.id} card={pick.id} bag={pick.bag}");
                homePool?.Remove(pick);homeChoice=default;homeCardUntil=0;
            }
            return HomeState.Wait;
        }
        var cc=CC.SafeGetController(pick);
        if(!cc||cc.slot!=null||cc.card?.uid!=pick.uid||!Empty(slot)||panel.Current?.Pointer!=rite.Pointer||
           !slot.IsCardSatisified(pick))return HomeState.Changed;
        int uid=pick.uid;
        slot.DropCard(cc);
        homePool?.Remove(pick);
        if(slot.Current?.uid!=uid)return HomeState.Changed;
        if(recalled)manualReused++;
        if(hunt){
            HuntGreeting(panel,uid);
        }else if(visit){
            homeLeadUid=uid;homeGreeting=rite.id==5002006?1:0;
            homeChoice=default;homeCardUntil=0;
            if(rite.id==5002006)Steward.Self.Log.LogInfo($"Bookshop visitor={pick.id} score={HouseScore(pick)}");
        }else if(!single){
            homeCardUntil=0;
            homeChoice=recalled||partner==null?default:(partner,null,2,uid,0);
            if(slot.Index==0)homeLeadUid=uid;else homeHelperUid=uid;
            homeGreeting=slot.Index+1;
            if(homePending)homeTimeout=Time.unscaledTime+6;
            Steward.Self.Log.LogInfo($"Household s{slot.Index+1} card={pick.id} score={HouseScore(pick)}");
        }
        return HomeState.Placed;
    }
    // These fields are owned by a single manual button press.
    Dictionary<int,int> manualLast,manualFees;
    int propCount;
    string missingProp;
    readonly HashSet<int> manualPaidSlots=new();
    bool manualStaffed;
    int manualGold,raceRider,raceMount,raceStake;
    string manualFeedback;
    [HideFromIl2Cpp]
    void FinishManual(G g,string message){
        homePending=false;homePool=null;manualShortlist=null;visitView=null;pendingParty=null;privilegeLayout=null;
        int bag=homeBackBag;
        homeBackBag=-1;
        if((uint)bag<4&&Common.Player.BagIndex!=bag&&g.ritePanel.Current?.Pointer==homeRite){
            var toggle=g.GetBagToggle(bag);
            if(toggle)toggle.isOn=true;
        }
        Notify(message);
        if(manualBegin!=0){
            var end=System.Diagnostics.Stopwatch.GetTimestamp();
            long Ms(long dt)=>dt*1000/System.Diagnostics.Stopwatch.Frequency;
            long payment=manualPayAt==0?0:Ms(end-manualPayAt);
            string house=$" planMs={Ms(homePlanTime)} popMs={Ms(homePopTime)} greetings={homeGreetingsClosed} skipped={visitMissing.Count} props={propCount}";
            Steward.Self.Log.LogInfo($"Manual {g.ritePanel.Current?.id} recalled={manualReused} ticks={manualTicks} gold={manualGold} payMs={payment}{house} totalMs={Ms(end-manualBegin)}");
            manualBegin=0;
        }
    }
    [HideFromIl2Cpp]
    void TickHome(G g){
        // Continue only on verified progress. Each pass rechecks the current
        // player, panel, seats, funds and formation. A pending UI always yields.
        for(int pass=0;pass<8;pass++){
            int paid=manualPaidSlots.Count;
            bool sawPopup=homePopSince!=0;
            TickHomeStep(g);
            if(!homePending||!g.HasRitePanelShow()||g.ritePanel.Current?.Pointer!=homeRite||Busy(g))return;
            var panel=g.ritePanel;
            if(!panel.slotPopsRunning){
                // Only the fixed, per-army stipends form one payment batch.
                // Optional purchases must still observe a manual replacement.
                if(panel.Current.id!=Muster||paid==manualPaidSlots.Count)return;
                continue;
            }
            if(Common.Player?.Pointer!=homeOwner||Common.Player.round!=homeDay)return;
            homePopSince=System.Diagnostics.Stopwatch.GetTimestamp();
            // Let the native visit and household callbacks settle and recheck
            // their speakers before dismissing a greeting or paying.
            int id=panel.Current.id;
            if(!sawPopup&&(BookHunt(id)||id is 5002006 or 5000001 or ShadowTemple))return;
            int closed=homeGreetingsClosed;
            AdvanceHouseGreeting(panel,panel.Current);
            if(closed==homeGreetingsClosed||panel.slotPopsRunning)return;
        }
    }
    [HideFromIl2Cpp]
    void TickHomeStep(G g){
        float now=Time.unscaledTime;
        homeCheck=now+StepInterval;
        var p=Common.Player;
        if(p==null||p.Pointer!=homeOwner||p.round!=homeDay||!g.HasRitePanelShow()||
           g.ritePanel.Current?.Pointer!=homeRite||Busy(g)){
            homePending=false;manualShortlist=null;visitView=null;pendingParty=null;privilegeLayout=null;until=0;refresh=0;return;
        }
        var panel=g.ritePanel;var rite=panel.Current;
        if(manualBegin!=0){manualTicks++;homeCheck=now;}
        if(homePopSince!=0){
            homePopTime+=System.Diagnostics.Stopwatch.GetTimestamp()-homePopSince;
            homePopSince=0;
        }
        if(now>homeTimeout){FinishManual(g,"请检查空位");return;}
        if(rite.IsCleaned||rite.start&&!rite.data.auto_begin){FinishManual(g,"任务状态已变");return;}
        if(panel.slotPopsRunning)return;
        if(panel.Slots==null||panel.Slots.Count==0)return;
        if(visitView!=null&&WaitingForVisitCard(g,rite,now))return;
        if(rite.id!=5000001){TickManual(g,panel,rite);return;}
        int closed=HouseClosedDays(p,rite.id);
        if(closed>0){FinishManual(g,"家业停业 "+closed+" 天");return;}
        // At most two people and the optional bonus. A bag switch or a popup
        // yields immediately. Every drop is checked against the live panel.
        for(int step=0;step<3;step++){
            var state=HomeStep(g,panel,rite,manualLast);
            if(state==HomeState.Wait)return;
            if(state!=HomeState.Placed){
                FinishManual(g,state==HomeState.Changed?"请检查人选":state==HomeState.Bonus?"收益牌 +1 金":
                    homePlaced>0?"已安排 "+homePlaced+" 人":state==HomeState.Done?"家业已安排":"没有可安排的人选");
                return;
            }
            homePlaced++;
            if(panel.Current?.Pointer!=homeRite||panel.slotPopsRunning||!g.HasRitePanelShow()||Busy(g)||
               Common.Player?.Pointer!=homeOwner||p.round!=homeDay||rite.IsCleaned||rite.start&&!rite.data.auto_begin)return;
        }
    }
    [HideFromIl2Cpp]
    void Assign(){
        var g=G.Inst;
        if(!g||!g.HasRitePanelShow()||g.CurrentDrag!=null||modal.activeSelf||running||homePending||Busy(g))return;
        var panel=g.ritePanel;var rite=panel.Current;var p=Common.Player;
        if(p==null||rite==null||rite.data==null||rite.IsCleaned)return;
        if(rite.start&&!rite.data.auto_begin){Notify("任务已开始");return;}
        if(panel.slotPopsRunning){Notify("请等提示结束");return;}
        int closed=HouseClosedDays(p,rite.id);
        if(closed>0){
            Notify("家业停业 "+closed+" 天");
            Steward.Self.Log.LogInfo($"Household closed day={p.round} remaining={closed}, assignment skipped");
            return;
        }
        // 吐露真相: the three player-only slots are mutually exclusive story
        // decisions. Never restore a previous choice or propose the first slot.
        if(rite.id==5006680){
            for(int k=2;k<=4;k++){
                if(InSeat(panel,rite,k)!=null){Notify("已选，请确认");return;}
            }
            var hand=p.cards;
            for(int i=0,n=hand.Count;i<n;i++){
                var c=hand[i];
                if(c==null||!CardExtensions.IsHandCard(c)||!CardExtensions.IsChar(c)||PersonKey(c)!=Hero)continue;
                for(int j=0;j<panel.Slots.Count;j++){
                    var seat=panel.Slots[j];
                    if(seat&&seat.Index is >=1 and <=3&&seat.gameObject.activeInHierarchy&&seat.IsCardSatisified(c)){
                        Notify("请手放主角");return;
                    }
                }
            }
            Notify("无空闲主角");return;
        }
        passUid=-1;homePlaced=manualGold=0;
        raceRider=raceMount=raceStake=0;
        homeOwner=p.Pointer;homeDay=p.round;homeRite=rite.Pointer;
        ResetHomeBonus();homeBackBag=p.BagIndex;
        int visitPass=PassId(rite.id);
        bool hunt=BookHunt(rite.id),quick=hunt||visitPass!=0||rite.id==5000001||rite.id==Muster||ThreeFronts(rite.id);
        manualShortlist=null;manualTicks=manualReused=0;manualPayAt=0;
        manualBegin=System.Diagnostics.Stopwatch.GetTimestamp();
        manualLast=PreviousCards(p,panel,rite.id);
        if(quick&&rite.id!=5000001)IndexPrevious(p,hunt,visitPass);
        manualFees=rite.id==5000001?null:GoldSlots(rite.id);
        manualPaidSlots.Clear();
        formation.Clear();forcesPlaced=false;propCount=0;missingProp=null;
        manualStaffed=false;manualFeedback=null;
        homePool=null;homePending=true;homeTimeout=Time.unscaledTime+6;
        Notify("正在安排…");
        TickHome(g);
    }
    // The vanilla LastState button also restores consumables and their counts.
    // Use its per-player, per-rite IDs only. Do not mutate the saved dictionary.
    [HideFromIl2Cpp]
    static Dictionary<int,int> PreviousCards(Player p,P panel,int id){
        var result=new Dictionary<int,int>();
        try{
            var history=p.last_round_rite_data;
            if(history==null||!history.ContainsKey(id)||panel.Slots==null)return result;
            var prior=history[id];
            if(prior==null)return result;
            for(int i=0;i<panel.Slots.Count;i++){
                var seat=panel.Slots[i];if(!seat)continue;
                int k=seat.Index+1;string key="s"+k;
                if(!prior.ContainsKey(key))continue;
                var card=prior[key];
                if(card!=null&&card.id>0)result[k]=card.id;
            }
        }catch(Exception ex){Steward.Self.Log.LogWarning("Previous team unavailable: "+ex.Message);}
        return result;
    }
    [HideFromIl2Cpp]
    void TickManual(G g,P panel,Rite rite){
        if(ThreeFronts(rite.id)){
            DeployForces(g,panel,rite);
            return;
        }
        if(!manualStaffed){
            if(BookHunt(rite.id)){
                // Only s2 takes a follower. The shopkeeper and optional item
                // are never candidates, even on a repeat with no saved helper.
                var state=HomeStep(g,panel,rite,manualLast);
                if(state==HomeState.Wait)return;
                if(state==HomeState.Changed){FinishManual(g,"请检查人选");return;}
                if(state==HomeState.Placed)homePlaced++;
                if(state==HomeState.Done)homeHelperUid=InSeat(panel,rite,2)?.uid??0;
                manualFeedback=state==HomeState.Unavailable?"没有可安排的人选":homePlaced>0?"已安排 1 人":"已保留人选";
            }else if(PassId(rite.id)!=0){
                // A bath pass must be in place before testing non-nobles.
                var pass=PreparePass(g,panel,rite,false);
                if(pass==PassState.Wait)return;
                if(pass==PassState.Blocked||pass==PassState.NoStaff){
                    FinishManual(g,pass==PassState.NoStaff?"没有可安排的人选":"请检查"+PassName(rite.id));return;
                }
                visitPaymentUid=InSeat(panel,rite,prices[rite.id].slot)?.uid??0;
                var state=HomeStep(g,panel,rite,manualLast);
                if(state==HomeState.Wait)return;
                if(state!=HomeState.Placed&&state!=HomeState.Done){FinishManual(g,"请检查人选");return;}
                if(state==HomeState.Done)homeLeadUid=InSeat(panel,rite,1)?.uid??0;
                manualFeedback=pass==PassState.Seated?"已放"+PassName(rite.id)+"和人物":
                    pass==PassState.Occupied?"已保留手动付款":"已安排人选";
                if(rite.id==5002006&&pass!=PassState.Occupied){
                    manualFeedback=state==HomeState.Done?"已保留人选":
                        (manualReused>0?"沿用上次":"空闲最高")+" · "+HouseScore(InSeat(panel,rite,1))+" 点";
                }
            }else if(!PlacePeople(g,panel,rite))return;
            manualStaffed=true;
        }
        if(panel.Current?.Pointer!=homeRite||panel.slotPopsRunning||Busy(g))return;
        if(PassId(rite.id)!=0){
            if(!g.HasRitePanelShow()||Common.Player?.Pointer!=homeOwner||Common.Player.round!=homeDay||
               rite.IsCleaned||rite.start&&!rite.data.auto_begin)return;
            if(homeLeadUid==0||ShownBookCard(panel,1)!=homeLeadUid||
               visitPaymentUid!=0&&InSeat(panel,rite,prices[rite.id].slot)?.uid!=visitPaymentUid){
                FinishManual(g,rite.id==5002006?"书店卡牌已变":"浴场卡牌已变");return;
            }
        }
        if(rite.id==Privilege){FinishManual(g,manualFeedback);return;}
        if(rite.id==Muster&&!DeployForces(g,panel,rite))return;
        if(manualPayAt==0)manualPayAt=System.Diagnostics.Stopwatch.GetTimestamp();
        missingProp=null;
        if(!FillRequired(g,panel,rite))return;
        if(HorseRace(rite.id)){
            PrepareRace(g,panel,rite);
            return;
        }
        if(BookHunt(rite.id)){
            if(!g.HasRitePanelShow()||Common.Player?.Pointer!=homeOwner||Common.Player.round!=homeDay||
               rite.IsCleaned||rite.start&&!rite.data.auto_begin)return;
            if(HuntVisitorChanged(panel,rite)){
                FinishManual(g,"淘书人选已变");return;
            }
        }
        PayMinimum(g,panel,rite);
    }
    [HideFromIl2Cpp]
    static Card InSeat(P panel,Rite rite,int k){
        var slots=panel.Slots;
        for(int i=0;i<slots.Count;i++){
            var slot=slots[i];
            if(slot&&slot.Index==k-1)return slot.Current??At(rite,k);
        }
        return At(rite,k);
    }
    [HideFromIl2Cpp]
    bool PlacePeople(G g,P panel,Rite rite){
        bool star=rite.id==StarContract,mint=rite.id==5006685,muster=rite.id==Muster;
        Card Seated(int k)=>InSeat(panel,rite,k);
        bool Stop(string msg){FinishManual(g,msg);return false;}
        if(mint&&MintPair(Seated(1),Seated(2))){manualFeedback="造币双人已齐";return true;}
        bool dogLure=rite.id==5002501&&!NeedsPayment(rite.id,2,false,manualLast,Seated);
        // Only known non-sacrificial alternatives can recall a person in a
        // payment slot. Never offer a spare character as an ingredient.
        bool UsePerson(int k)=>dogLure&&k==2||
            (rite.id is 5000831 or 5008179 or 5008199 or 5008216 or 5008235)&&
            manualLast.TryGetValue(k,out int id)&&id!=CoinId;
        bool ReuseGold(int k)=>manualLast.TryGetValue(k,out int id)&&id==CoinId;
        bool PersonSlot(int k){
            if(!PartySeat(rite.id,k))return false;
            if(muster)return k is 1 or 15 or 16;
            if(HorseRace(rite.id))return k==1;
            if(requiredItems.TryGetValue(rite.id,out var fixedItems)&&fixedItems.ContainsKey(k))return false;
            if(manualFees.ContainsKey(k)&&!UsePerson(k))return false;
            // Do not fill a mutually exclusive role ahead of a remembered
            // payment. Leave sacrifices and tributes to the player.
            return rite.id switch {
                5001001=>k==5,
                5000133=>k==2,
                StarContract=>k>=3&&k<=7,
                5004005 or 5004006 or 5004007=>k!=4,
                5006639=>k!=5,
                5006646 when k is 1 or 4=>!ReuseGold(2),
                5008164 when k is 3 or 4=>!ReuseGold(5),
                5008179 when k is 3 or 7=>!ReuseGold(4)&&!ReuseGold(8),
                5008199 when k==4=>!ReuseGold(3)&&Seated(3)==null,
                5008250 when k==2=>!ReuseGold(3)&&Seated(3)==null,
                _=>true
            };
        }
        var slots=new List<S>();
        bool temple=rite.id==ShadowTemple,privilege=rite.id==Privilege;
        bool planned=temple||privilege;
        var board=privilege?new Card[11]:null;
        var occupied=new HashSet<int>();
        for(int i=0;i<panel.Slots.Count;i++){
            var s=panel.Slots[i];
            if(!s||s.Slot==null)continue;
            int k=s.Index+1;
            var seated=s.Current??At(rite,k);
            if(privilege&&k>=1&&k<=10)board[k]=seated;
            if(seated!=null){occupied.Add(seated.uid);continue;}
            if(s.Slot.is_enemy||s.Slot.open_adsorb||!s.gameObject.activeInHierarchy)continue;
            if(!PersonSlot(k))continue;
            slots.Add(s);
        }
        if(privilege){
            for(int k=1;k<=10;k++){
                board[k]??=At(rite,k);
                if(privilegeLayout!=null&&privilegeLayout[k]!=(board[k]?.uid??0))return Stop("牌面已变，请重试");
            }
            if(board[1]!=null&&(Polluter(board[2])||Polluter(board[3])||Polluter(board[4])))
                return Stop("污染者会毁掉乙太");
        }
        var order=star||muster||planned?slots.OrderBy(s=>s.Index).ToList():
            slots.OrderBy(s=>s.transform.position.x).ThenBy(s=>s.Index).ToList();
        bool Drop(S slot,int k,Card person){
            int uid=person.uid;
            if(!slot.gameObject.activeInHierarchy||Seated(k)!=null||
               !CardExtensions.IsHandCard(person)||!Fits(slot,person))return Stop("请检查卡槽");
            if(!ReadyForDrop(g,person)){
                if(planned)WaitForVisitCard(person);
                return false;
            }
            var ctl=CC.SafeGetController(person);
            if(!ctl||ctl.slot!=null||ctl.card?.uid!=uid||panel.Current?.Pointer!=homeRite)return Stop("请检查人选");
            slot.DropCard(ctl);
            if(slot.Current?.uid!=uid)return Stop("请检查卡槽");
            if(muster)formation[k]=uid;
            if(planned){
                pendingParty.Remove(k);
                if(temple){homeGreeting=k;homeHelperUid=uid;}
                else{board[k]=person;privilegeLayout[k]=uid;}
                homeTimeout=Time.unscaledTime+6;
            }else if(panel.slotPopsRunning){
                // Only the card actually placed by this click may speak the
                // repeated, informational intelligence hint.
                homeGreeting=k;homeHelperUid=uid;
            }
            homePlaced++;
            return true;
        }
        // Retain only unplaced people across bag changes and ordinary hints.
        // Recheck the live board and card before each native drop.
        bool PlaceParty(){
            foreach(var slot in order){
                if(!DeploymentOpen(g,panel,rite))return false;
                if(!slot)return Stop("请检查盟友位");
                int k=slot.Index+1;
                if(!pendingParty.TryGetValue(k,out var person))continue;
                if(visitMissing.Contains(person.uid)||occupied.Contains(person.uid)||Excluded(person)||
                   !CardExtensions.IsChar(person))return Stop("请检查盟友");
                if(!Drop(slot,k,person))return false;
            }
            if(privilege){
                if(pendingParty.Count!=0)return Stop("请检查人物位");
                manualFeedback=PrivilegeResult(board);
                return true;
            }
            int count=0;
            for(int k=3;k<=5;k++)if(Seated(k)!=null)count++;
            manualFeedback=count<3?"盟友 "+count+"/3 · 缺人":Seated(2)!=null?"已保留手放祭品":"盟友已齐";
            return true;
        }
        if(planned&&pendingParty!=null)return PlaceParty();
        long planStarted=planned?System.Diagnostics.Stopwatch.GetTimestamp():0;
        var pool=new Dictionary<int,Card>();
        var cards=Common.Player.cards;
        for(int i=0,n=order.Count==0?0:cards.Count;i<n;i++){
            var c=cards[i];
            if(c==null||occupied.Contains(c.uid)||!CardExtensions.IsHandCard(c)||!CardExtensions.IsChar(c))continue;
            var cc=c.gameObject?CC.SafeGetController(c):null;
            if(!HandViewFree(c,cc))continue;
            pool[c.uid]=c;
        }
        bool MainHero(Card c)=>(c.id is 2000001 or 2000002 or 2000003)&&CardExtensions.GetTag(c,"player",false)>0;
        var ranked=privilege?pool.Values.Where(c=>!Excluded(c)).ToList():RankPeople(rite,pool.Values);
        if((star||muster)&&!System.IO.File.Exists(ExclusionPath)){
            ranked.AddRange(pool.Values.Where(c=>(MainHero(c)||star&&c.id==2000861)&&Excluded(c)));
        }
        bool Fits(S slot,Card c){
            int k=slot.Index+1;
            if(privilege&&k<=4&&(board[1]==null||Polluter(c)))return false;
            if(muster){
                if(k==1)return MainHero(c)&&slot.IsCardSatisified(c);
                if(MainHero(c)||CardExtensions.GetTag(c,"army",false)>0)return false;
            }
            if(manualFees.ContainsKey(k)&&!(dogLure&&k==2)&&UsedBefore(manualLast,k,c)==0)return false;
            if(star){
                if(slot.Index==2)return MainHero(c)&&slot.IsCardSatisified(c);
                if(Excluded(c)&&!(c.id==2000861&&slot.Index>=4))return false;
            }
            return slot.IsCardSatisified(c);
        }
        var legal=order.ToDictionary(s=>s.Index+1,s=>ranked.Where(c=>Fits(s,c)).Select(c=>c.uid).ToList());
        if(star&&Seated(3)==null&&(!legal.TryGetValue(3,out var heroes)||heroes.Count==0))return Stop("请指定容器");
        var byKey=order.ToDictionary(s=>s.Index+1);
        var plan=privilege?PlanPrivilege(board,ranked,legal,manualLast):
            PlanRoles(rite.id,order.Select(s=>s.Index+1).ToList(),ranked,legal,
            k=>!byKey[k].Slot.is_empty||byKey[k].Slot.is_key!=0,Seated,manualLast);
        if(planned){
            if(privilege)privilegeLayout=board.Select(c=>c?.uid??0).ToArray();
            pendingParty=plan.ToDictionary(x=>x.Key,x=>pool[x.Value]);
            homePlanTime+=System.Diagnostics.Stopwatch.GetTimestamp()-planStarted;
            return PlaceParty();
        }
        if(muster){
            bool Missing(int k)=>Seated(k)==null&&!plan.ContainsKey(k);
            if(Missing(1))return Stop("请手放主角");
            if(Missing(15))return Stop("缺传令官");
            if(Missing(16))return Stop("缺旗手");
        }
        int Opening(Card vessel,Card host){
            var roles=RoleStats(StarContract);
            return SumStats(vessel,roles[3])+SumStats(host,roles[4]);
        }
        if(star){
            Card Pick(int k)=>Seated(k)??(plan.TryGetValue(k,out int id)?pool[id]:null);
            var vessel=Pick(3);var host=Pick(4);
            if(vessel==null||host==null||Pick(5)==null)return Stop("缺合适人选");
            int gap=StarMinimum-Opening(vessel,host);
            if(gap>0)return Stop("还差 "+gap+" 点");
        }
        foreach(var slot in order){
            if(panel.Current?.Pointer!=homeRite||panel.slotPopsRunning||muster&&!DeploymentOpen(g,panel,rite))return false;
            if(!slot)return Stop("请检查卡槽");
            int k=slot.Index+1;
            if(!plan.TryGetValue(k,out int uid))continue;
            if(!Drop(slot,k,pool[uid]))return false;
        }
        if(panel.Current?.Pointer!=homeRite)return false;
        // A prerequisite placed above can unlock another seat. Replan only
        // when at least one new placement succeeded, never loop on an empty plan.
        if(!star&&!mint&&plan.Count!=0&&ranked.Count>plan.Count){
            for(int i=0;i<panel.Slots.Count;i++){
                var s=panel.Slots[i];
                if(!s||s.Slot==null||s.Slot.is_enemy||s.Slot.open_adsorb||!s.gameObject.activeInHierarchy)continue;
                int k=s.Index+1;
                if(!PersonSlot(k))continue;
                if(!plan.ContainsKey(k)&&Seated(k)==null&&
                   ranked.Any(c=>!plan.ContainsValue(c.uid)&&CardExtensions.IsHandCard(c)&&Fits(s,c)))return false;
            }
        }
        if(star){
            var vessel=Seated(3);var host=Seated(4);
            if(vessel==null||host==null||Seated(5)==null)return Stop("请检查卡槽");
            manualFeedback="门槛 "+Opening(vessel,host)+"/"+StarMinimum;
        }else if(mint&&MintPair(Seated(1),Seated(2)))manualFeedback="造币双人已齐";
        else if(rite.id is 5002010 or 5002011)manualFeedback="请手动选购";
        else manualFeedback=homePlaced>0?"已安排 "+homePlaced+" 人":order.Count==0?"没有空位":"没有可安排的人选";
        return true;
    }
    [HideFromIl2Cpp]
    static bool Polluter(Card c)=>c!=null&&CardExtensions.GetTag(c,"lock_138",false)>0;
    [HideFromIl2Cpp]
    static int PrivilegePoints(Card c)=>c==null?0:CardExtensions.GetTag(c,"social",false)+CardExtensions.GetTag(c,"charm",false);
    [HideFromIl2Cpp]
    static int PrivilegeRow(Card[] board,int first)=>PrivilegePoints(board[first])+PrivilegePoints(board[first+1])+
        PrivilegePoints(board[first+2])+PrivilegePoints(board[first+3]);
    [HideFromIl2Cpp]
    static string PrivilegeResult(Card[] board){
        int a=PrivilegeRow(board,2),b=PrivilegeRow(board,7);
        bool stock=board[1]!=null;
        if(stock&&a>=PrivilegeMin)return b>=PrivilegeMin?"两排均达标":"乙太达标";
        if(b>=PrivilegeMin)return "金币达标";
        return stock?"乙差"+(PrivilegeMin-a)+" 金差"+(PrivilegeMin-b):"金币差"+(PrivilegeMin-b)+"点";
    }
    // s2..4 and s7..9 are separate parties. Only count an assist already placed
    // by the player. Searching the two rows jointly avoids stranding both just
    // below 25, or spending the strongest people on an already qualified row.
    [HideFromIl2Cpp]
    static Dictionary<int,int> PlanPrivilege(Card[] board,List<Card> pool,
        Dictionary<int,List<int>> legal,Dictionary<int,int> previous){
        bool stock=board[1]!=null;
        int[] keys={2,3,4,7,8,9};
        var scores=pool.ToDictionary(c=>c.uid,c=>(c,points:PrivilegePoints(c)));
        var options=new (int uid,int points,int recalled)[keys.Length][];
        for(int i=0;i<keys.Length;i++){
            int k=keys[i];
            if(board[k]!=null||!stock&&k<5||!legal.TryGetValue(k,out var ids))continue;
            var candidates=ids.Select(uid=>(uid,scores[uid].points,recalled:UsedBefore(previous,k,scores[uid].c)))
                .Where(x=>x.points>0).OrderByDescending(x=>x.points).ThenByDescending(x=>x.recalled).ThenBy(x=>x.uid).ToList();
            // At most five other seats can block higher scores. Keep a previous
            // occupant outside that bound for ties between successful teams.
            var shortlist=candidates.Take(keys.Length).ToList();
            if(!shortlist.Any(x=>x.recalled!=0))shortlist.AddRange(candidates.Where(x=>x.recalled!=0).Take(1));
            options[i]=shortlist.ToArray();
        }
        var picked=new int[keys.Length];
        var best=new int[keys.Length];
        var used=new HashSet<int>();
        var optimum=(-1,0,0,0,0);
        void Search(int i,int a,int b,int recalled){
            if(i==keys.Length){
                // Both rewards, then ether, then gold. If neither works yet,
                // get one row as close as possible for a manual assist.
                int reward=(stock&&a>=PrivilegeMin?2:0)+(b>=PrivilegeMin?1:0);
                var rank=(reward,reward==0?(stock?a:b):0,-used.Count,recalled,a+b);
                if(rank.CompareTo(optimum)>0){optimum=rank;picked.CopyTo(best,0);}
                return;
            }
            bool upper=i<3;
            if(options[i]!=null&&(upper?a:b)<PrivilegeMin){
                foreach(var c in options[i]){
                    if(!used.Add(c.uid))continue;
                    picked[i]=c.uid;
                    Search(i+1,upper?a+c.points:a,upper?b:b+c.points,recalled+c.recalled);
                    used.Remove(c.uid);
                }
            }
            picked[i]=0;
            Search(i+1,a,b,recalled);
        }
        Search(0,stock?PrivilegeRow(board,2):0,PrivilegeRow(board,7),0);
        var plan=new Dictionary<int,int>();
        for(int i=0;i<keys.Length;i++)if(best[i]!=0)plan[keys[i]]=best[i];
        return plan;
    }
    // Only the three siege boards share these enemy / commander / support triplets.
    // Do not infer permission to spend items from an "any character" alternative.
    readonly Dictionary<int,int> formation=new();
    bool forcesPlaced;
    [HideFromIl2Cpp]
    static bool ThreeFronts(int task)=>task is 5010011 or 5010012 or 5010013;
    [HideFromIl2Cpp]
    bool DeploymentOpen(G g,P panel,Rite rite)=>g.HasRitePanelShow()&&panel.Current?.Pointer==homeRite&&
        Common.Player?.Pointer==homeOwner&&Common.Player.round==homeDay&&!rite.IsCleaned&&!rite.start&&
        !panel.slotPopsRunning&&!Busy(g);
    [HideFromIl2Cpp]
    static int ForceStrength(Card c)=>c==null?0:CardExtensions.GetTag(c,"battle",false)+CardExtensions.GetTag(c,"physique",false);
    [HideFromIl2Cpp]
    // Positive priorities are exclusive to this battle. Negative entries
    // also win a lane, but only count when the player placed them by hand.
    static int SiegeTrick(int task,Card c)=>c?.id switch {
        2000677 when task==5010011=>3, // 军队的支持 also recruits the defenders
        2000289 when task==5010011=>2, // 萨达尔尼的信物 is kept
        2000389 when task==5010011=>1, // 螺旋钻地机
        2000678 when task==5010012=>1, // 国民的支持
        2000679 or 2001334 when task==5010013=>1, // 官吏的支持 / 宫墙的秘密
        2000477 or 2000385 when ThreeFronts(task)=>-1,
        2000888 when task is 5010011 or 5010012=>-1,
        _=>0
    };
    [HideFromIl2Cpp]
    bool DeployForces(G g,P panel,Rite rite){
        bool muster=rite.id==Muster;
        bool Stop(string message){FinishManual(g,message);return false;}
        if(rite.start)return Stop("任务已开始");
        if(!DeploymentOpen(g,panel,rite))return false;
        Card Seated(int k)=>InSeat(panel,rite,k);
        foreach(var pair in formation)
            if(Seated(pair.Key)?.uid!=pair.Value)return Stop("布阵已变");
        if(muster){
            if(Seated(1)==null||Seated(2)==null||Seated(15)==null||Seated(16)==null)return Stop("请补必需牌");
            if(forcesPlaced)return true;
        }
        var occupied=new HashSet<int>();
        var seats=new Dictionary<int,S>();
        for(int i=0;i<panel.Slots.Count;i++){
            var s=panel.Slots[i];
            if(!s||s.Slot==null)continue;
            int k=s.Index+1;
            var c=s.Current??At(rite,k);
            if(c!=null){formation[k]=c.uid;occupied.Add(c.uid);continue;}
            if(!s.Slot.is_enemy&&!s.Slot.open_adsorb&&s.gameObject.activeInHierarchy)seats[k]=s;
        }
        int Tag(Card c,string key)=>CardExtensions.GetTag(c,key,false);
        bool Free(Card c){
            if(c==null||occupied.Contains(c.uid)||!CardExtensions.IsHandCard(c))return false;
            var ctl=c.gameObject?CC.SafeGetController(c):null;
            return HandViewFree(c,ctl);
        }
        // Never take a reserved or opposing force, a tornado, or a scripted
        // sacrifice. The palace's middle bomb even removes the commander.
        bool Eligible(Card c,bool general){
            if(!Free(c)||general&&!CardExtensions.IsChar(c))return false;
            int trick=SiegeTrick(rite.id,c);
            if(!general&&trick<=0&&Tag(c,"army")<=0)return false;
            if(Tag(c,"adsorb_spec")>0||Tag(c,"lock_88")>0||Tag(c,"lock_89")>0||
               CardExtensions.IsChar(c)&&Excluded(c))return false;
            if(general)return Tag(c,"army")==0;
            if(trick>0)return c.id==2000389||Tag(c,"consumable")==0;
            if(c.id is 2000428 or 2000429 or 2000430 or 2000431||Tag(c,"consumable")>0)return false;
            return muster||c.id is not (2000888 or 2000677 or 2000678 or 2000679 or 2000477 or 2001334 or 2000289 or 2000389 or 2000385);
        }
        int Threat(int k,bool general){
            if(muster)return 0;
            int a=general?k+1:k;
            if(general&&SiegeTrick(rite.id,Seated(a))!=0)return -1000;
            return ForceStrength(Seated(a-2))-ForceStrength(Seated(general?a:a-1));
        }
        bool Fill(int[] keys,bool general){
            var open=keys.Where(k=>seats.ContainsKey(k)&&Seated(k)==null).ToList();
            if(open.Count==0)return true;
            var cards=Common.Player.cards;
            var pool=new List<Card>();
            var seen=new HashSet<int>();
            for(int i=0;i<cards.Count;i++){
                var c=cards[i];
                if(Eligible(c,general)&&seen.Add(c.uid))pool.Add(c);
            }
            if(pool.Count==0)return true;
            var cost=new long[open.Count,pool.Count+open.Count];
            var power=pool.Select(ForceStrength).ToArray();
            for(int i=0;i<open.Count;i++){
                int k=open[i],gap=Threat(k,general);
                var partner=muster?null:Seated(general?k+1:k-1);
                for(int j=0;j<pool.Count;j++){
                    var c=pool[j];
                    // The city and palace remove the Blue Turbans with this leader.
                    bool loss=(rite.id is 5010012 or 5010013)&&
                        (general?c.id==2000064&&partner?.id==2000780:c.id==2000780&&partner?.id==2000064);
                    if(loss||!seats[k].IsCardSatisified(c)){cost[i,j]=1;continue;}
                    // Maximise filled lanes, then guaranteed wins before armies.
                    // Recruit the strongest defenders and save generals for real fights.
                    int trick=general?0:SiegeTrick(rite.id,c);
                    long merit=trick>0?1000000000L+trick*10000000L+gap*10000L+
                        (c.id==2000677?ForceStrength(Seated(k-2))*10L:0):
                        gap==-1000?-power[j]:power[j]*(10000L+gap)+gap;
                    cost[i,j]=-1000000000000L-merit-UsedBefore(manualLast,k,c);
                }
            }
            var chosen=BestColumns(cost);
            for(int i=0;i<open.Count;i++){
                if(chosen[i]>=pool.Count)continue;
                if(!DeploymentOpen(g,panel,rite))return false;
                int k=open[i];var s=seats[k];var c=pool[chosen[i]];
                if(!s||!s.gameObject.activeInHierarchy||Seated(k)!=null||!Free(c)||!s.IsCardSatisified(c))
                    return Stop("请检查布阵");
                if(!ReadyForDrop(g,c))return false;
                var ctl=CC.SafeGetController(c);
                if(!DeploymentOpen(g,panel,rite)||!ctl||ctl.slot!=null||ctl.card?.uid!=c.uid||
                   Seated(k)!=null||!s.IsCardSatisified(c))return Stop("布阵已变");
                s.DropCard(ctl);
                if(s.Current?.uid!=c.uid)return Stop("请检查布阵");
                formation[k]=c.uid;occupied.Add(c.uid);
            }
            return DeploymentOpen(g,panel,rite);
        }
        if(muster){
            if(!Fill(new[]{3,4,5,6,7,8},false))return false;
            if(!Enumerable.Range(3,6).Any(k=>Seated(k)!=null&&Tag(Seated(k),"army")>0))return Stop("缺可用部队");
            forcesPlaced=true;
            return true;
        }
        int[] support={3,6,9};
        if(!Fill(support,false))return false;
        // An unsupported leader risks losing combat readiness even on a win.
        if(!support.Any(k=>Seated(k)!=null))return Stop("缺部队或妙计");
        // Never send a commander to the palace archive after a manual bomb.
        var guarded=support.Where(k=>Seated(k)!=null&&
            !(rite.id==5010013&&k==6&&Seated(k).id==2000385)).Select(k=>k-1).ToArray();
        if(!Fill(guarded,true))return false;
        int tactics=support.Count(k=>SiegeTrick(rite.id,Seated(k))!=0);
        int units=support.Count(k=>Seated(k)!=null&&SiegeTrick(rite.id,Seated(k))==0&&Tag(Seated(k),"army")>0);
        int leaders=support.Count(k=>Seated(k-1)!=null);
        return Stop(leaders+"将 "+units+"军 "+tactics+"计");
    }
    // Race s1 contributes survival, s2 physique. s3 is a consumable, s5 the opponent.
    // Keep user placements, including a smaller manual wager. Never press Confirm.
    [HideFromIl2Cpp]
    void PrepareRace(G g,P panel,Rite rite){
        var p=Common.Player;
        Card AtSeat(int k)=>InSeat(panel,rite,k);
        S Slot(int k){
            for(int i=0;i<panel.Slots.Count;i++){
                var s=panel.Slots[i];
                if(s&&s.Index+1==k&&s.Slot!=null&&!s.Slot.is_enemy&&!s.Slot.open_adsorb&&s.gameObject.activeInHierarchy)return s;
            }
            return null;
        }
        bool Current()=>g.HasRitePanelShow()&&panel.Current?.Pointer==homeRite&&Common.Player?.Pointer==homeOwner&&
            p.round==homeDay&&!rite.IsCleaned&&!rite.start&&!panel.slotPopsRunning&&!Busy(g);
        bool Free(Card c){
            if(c==null||!CardExtensions.IsHandCard(c))return false;
            var cc=c.gameObject?CC.SafeGetController(c):null;
            return HandViewFree(c,cc);
        }
        if(!Current())return;
        var rider=AtSeat(1);
        if(rider==null||!CardExtensions.IsChar(rider)){FinishManual(g,"请先安排骑手");return;}
        if(raceRider!=0&&rider.uid!=raceRider){FinishManual(g,"骑手已变");return;}
        raceRider=rider.uid;
        var mount=AtSeat(2);
        if(raceMount!=0&&mount?.uid!=raceMount){FinishManual(g,"坐骑已变");return;}
        var cards=p.cards;
        if(mount==null){
            var seat=Slot(2);
            if(!seat){FinishManual(g,"请检查坐骑槽");return;}
            int best=int.MinValue;
            for(int i=0,n=cards.Count;i<n;i++){
                var c=cards[i];
                if(c==null||CardExtensions.IsChar(c)||!Free(c)||CardExtensions.GetTag(c,"mount",false)<=0||
                   !seat.IsCardSatisified(c))continue;
                int score=CardExtensions.GetTag(c,"physique",false);
                if(mount==null||score>best||(score==best&&UsedBefore(manualLast,2,c)>UsedBefore(manualLast,2,mount))){
                    mount=c;best=score;
                }
            }
            if(mount==null){FinishManual(g,"没有空闲坐骑");return;}
            if(!ReadyForDrop(g,mount))return;
            var ctl=CC.SafeGetController(mount);
            if(!Current()||AtSeat(1)?.uid!=raceRider||AtSeat(2)!=null||!Free(mount)||!ctl||
               ctl.card?.uid!=mount.uid||!seat.IsCardSatisified(mount))return;
            seat.DropCard(ctl);
            if(!Current())return;
            if(seat.Current?.uid!=mount.uid){FinishManual(g,"请检查坐骑");return;}
        }
        raceMount=mount.uid;
        bool TeamReady()=>Current()&&AtSeat(1)?.uid==raceRider&&AtSeat(2)?.uid==raceMount;
        if(!TeamReady())return;
        var existing=AtSeat(4);
        if(raceStake==0&&existing!=null){FinishManual(g,"已保留手动下注");return;}
        bool SameBet()=>raceStake==0?AtSeat(4)==null:AtSeat(4)?.uid==raceStake&&AtSeat(4).count==manualGold;
        if(!SameBet()){FinishManual(g,"赌注已变");return;}
        var wager=Slot(4);
        if(!wager||!raceCaps.TryGetValue(rite.id,out int cap)){FinishManual(g,"请检查下注槽");return;}
        int left=cap-manualGold,amount=0;
        Card coins=null;
        long total=0;
        for(int i=0,n=cards.Count;i<n;i++){
            var c=cards[i];
            if(c==null||c.id!=CoinId||c.uid==raceStake||c.count<1||!Free(c))continue;
            if(existing==null&&!wager.IsCardSatisified(c))continue;
            total+=c.count;
            int take=Math.Min(c.count,left);
            if(take>amount||take==amount&&coins!=null&&c.count<coins.count){coins=c;amount=take;}
        }
        if(coins==null||amount<1){FinishManual(g,manualGold>0?"已下注 "+manualGold+" 金":"没有可用金币");return;}
        if(!PaymentReady(g,coins))return;
        var source=CC.SafeGetController(coins);
        if(!TeamReady()||!SameBet()||!Free(coins)||!source||source.card?.uid!=coins.uid||coins.count<amount)return;
        var exact=coins.count==amount?coins:source.CardSplit(amount);
        var purse=exact!=null&&exact.gameObject?CC.SafeGetController(exact):null;
        if(!purse||purse.slot!=null||purse.card?.uid!=exact.uid||exact.id!=CoinId||exact.count!=amount||
           !TeamReady()||!SameBet()){FinishManual(g,"请检查赌注");return;}
        if(existing==null){
            if(!wager.IsCardSatisified(exact)){FinishManual(g,"请检查赌注");return;}
            wager.DropCard(purse);
        }else if(!wager.CardStack(purse)){FinishManual(g,"请手动合并赌注");return;}
        var placed=wager.Current;
        if(placed==null||placed.id!=CoinId||placed.count!=manualGold+amount||
           existing==null&&placed.uid!=exact.uid){FinishManual(g,"请检查赌注");return;}
        raceStake=placed.uid;manualGold=placed.count;
        if(manualGold>=cap||total<=amount)FinishManual(g,"已下注 "+manualGold+" 金");
    }
    // Live slot flags are authoritative. "is" must name exactly one item in
    // the original JSON; several clauses share keys, especially inside "any".
    // Leave alternative rewards, arbitrary consumables and ranged costs alone.
    static readonly Dictionary<int,Dictionary<int,(int id,bool one)>> requiredItems=new();
    [HideFromIl2Cpp]
    bool FillRequired(G g,P panel,Rite rite){
        if(!requiredItems.TryGetValue(rite.id,out var items)||items.Count==0)return true;
        bool Live()=>g.HasRitePanelShow()&&panel.Current?.Pointer==homeRite&&
            Common.Player?.Pointer==homeOwner&&Common.Player.round==homeDay&&!rite.IsCleaned&&
            (!rite.start||rite.data.auto_begin)&&!panel.slotPopsRunning&&!Busy(g);
        bool Stop(string message){FinishManual(g,message);return false;}
        var cards=Common.Player.cards;
        for(int i=0;i<panel.Slots.Count;i++){
            var slot=panel.Slots[i];
            if(!slot||slot.Slot==null||!items.TryGetValue(slot.Index+1,out var spec))continue;
            int k=slot.Index+1;
            var held=slot.Current??At(rite,k);
            if(formation.TryGetValue(k,out int fixedUid)&&held?.uid!=fixedUid)return Stop("必需牌已变");
            if(held!=null||slot.Slot.is_empty||slot.Slot.is_enemy||slot.Slot.open_adsorb||
               !slot.gameObject.activeInHierarchy)continue;
            if(!Live())return false;
            Card pick=null;
            for(int j=0;j<cards.Count;j++){
                var c=cards[j];
                if(c==null||c.id!=spec.id||c.count<=0||!CardExtensions.IsHandCard(c)||CardExtensions.IsChar(c))continue;
                var view=c.gameObject?CC.SafeGetController(c):null;
                if(!HandViewFree(c,view))continue;
                bool used=false;
                for(int n=0;n<panel.Slots.Count;n++){
                    var other=panel.Slots[n];
                    if(other&&(other.Current??At(rite,other.Index+1))?.uid==c.uid){used=true;break;}
                }
                if(used||!slot.IsCardSatisified(c))continue;
                if(pick==null||c.count<pick.count||c.count==pick.count&&c.bag==Common.Player.BagIndex&&pick.bag!=c.bag)pick=c;
            }
            if(pick==null){
                missingProp=spec.id==2000287?"缺哑铃铛":"请补指定道具";
                continue;
            }
            if(!ReadyForDrop(g,pick))return false;
            var source=CC.SafeGetController(pick);
            if(!Live()||!source||source.slot!=null||source.card?.uid!=pick.uid||InSeat(panel,rite,k)!=null||
               !CardExtensions.IsHandCard(pick)||!slot.IsCardSatisified(pick))return Stop("请检查道具");
            var item=spec.one&&pick.count>1?source.CardSplit(1):pick;
            var ctl=item!=null&&item.gameObject?CC.SafeGetController(item):null;
            if(!ctl||ctl.slot!=null||ctl.card?.uid!=item.uid||item.id!=spec.id||spec.one&&item.count!=1||
               !Live()||InSeat(panel,rite,k)!=null||!slot.IsCardSatisified(item))return Stop("请检查道具");
            slot.DropCard(ctl);
            if(slot.Current?.uid!=item.uid)return Stop("请检查道具槽");
            formation[k]=item.uid;propCount++;
            if(!Live())return false;
        }
        return true;
    }
    // Only explicit coin costs. In particular a general consumable slot, a
    // negative coin condition or a mention of coins in the hint is not a price.
    static readonly Dictionary<int,Dictionary<int,int>> goldCache=new();
    static readonly Dictionary<int,int> raceCaps=new();
    [HideFromIl2Cpp]
    static bool HorseRace(int id)=>id is >=5002512 and <=5002515;
    [HideFromIl2Cpp]
    static Dictionary<int,int> GoldSlots(int task){
        if(goldCache.TryGetValue(task,out var cached))return cached;
        var fees=new Dictionary<int,int>();
        var items=new Dictionary<int,(int id,bool one)>();
        void FixedItem(int k,JsonElement slot,JsonElement cond){
            bool Manual(string name)=>slot.TryGetProperty(name,out var flag)&&flag.ValueKind==JsonValueKind.Number&&
                flag.TryGetInt32(out int value)&&value==0;
            if(cond.ValueKind!=JsonValueKind.Object||!Manual("is_empty")||!Manual("is_enemy")||!Manual("open_adsorb"))return;
            int id=0;bool one=false;
            foreach(var clause in cond.EnumerateObject()){
                if(clause.Name=="is"){
                    if(id!=0||clause.Value.ValueKind!=JsonValueKind.Number||!clause.Value.TryGetInt32(out id)||id<=0)return;
                }else if(clause.Name.StartsWith("cost.",StringComparison.Ordinal)){
                    if(one||clause.Value.ValueKind!=JsonValueKind.Number||!clause.Value.TryGetInt32(out int n)||n!=1)return;
                    one=true;
                }else if(clause.Name is "any" or "all")return;
            }
            if(id>0&&id!=CoinId&&Common.GetCardNode(id)?.type=="item")items[k]=(id,one);
        }
        int Minimum(JsonElement cond){
            if(cond.ValueKind!=JsonValueKind.Object)return 0;
            int min=0;
            foreach(var part in cond.EnumerateObject()){
                int amount=0;
                if(part.Name=="all"||part.Name=="any")amount=Minimum(part.Value);
                else if(part.Name is "cost.金币" or "cost.金币=" or "cost.金币>=" or "cost.coin" or "cost.coin=" or "cost.coin>="){
                    var value=part.Value;
                    if(value.ValueKind==JsonValueKind.Array&&value.GetArrayLength()>0)value=value[0];
                    if(value.ValueKind==JsonValueKind.Number)value.TryGetInt32(out amount);
                }
                if(amount>0&&(min==0||amount<min))min=amount;
            }
            return min;
        }
        try{
            string path=System.IO.Path.Combine(BepInEx.Paths.GameRootPath,"Sultan's Game_Data","StreamingAssets","config","rite",task+".json");
            if(System.IO.File.Exists(path)){
                using var doc=JsonDocument.Parse(System.IO.File.ReadAllText(path),
                    new JsonDocumentOptions{CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true});
                if(doc.RootElement.TryGetProperty("cards_slot",out var slots)&&slots.ValueKind==JsonValueKind.Object){
                    foreach(var e in slots.EnumerateObject()){
                        if(e.Name.Length<2||e.Name[0]!='s'||!int.TryParse(e.Name.Substring(1),out int k)||k<1||
                           e.Value.ValueKind!=JsonValueKind.Object||!e.Value.TryGetProperty("condition",out var cond))continue;
                        if(task==5002006&&(k==1||k==3)&&e.Value.TryGetProperty("pops",out var pops)&&pops.ValueKind==JsonValueKind.Array){
                            // Only the ordinary random chatter from s1 and s3. Do not
                            // dismiss extra story actions or text on any other speaker.
                            foreach(var pop in pops.EnumerateArray()){
                                if(!pop.TryGetProperty("action",out var action)||action.ValueKind!=JsonValueKind.Object||
                                   action.EnumerateObject().Count()!=1||!action.TryGetProperty("choose",out var lines)||
                                   lines.ValueKind!=JsonValueKind.Object)continue;
                                foreach(var line in lines.EnumerateObject()){
                                    if(line.Value.ValueKind!=JsonValueKind.String||!Regex.IsMatch(line.Name,k==1?
                                       @"^pop\.5002006_s1_(0[1-9]|1[0-9]|2[0-3])\.self$":@"^pop\.5002006_s3_0[2-4]\.s5$"))continue;
                                    bookGreetings.Add((k==1?1:5,line.Value.GetString().Trim()));
                                }
                            }
                        }
                        int amount=Minimum(cond);
                        if(amount>0)fees[k]=amount;
                        else FixedItem(k,e.Value,cond);
                        if(k==4&&HorseRace(task)&&amount==1&&
                           (cond.TryGetProperty("cost.金币",out var bet)||cond.TryGetProperty("cost.coin",out bet))&&
                           bet.ValueKind==JsonValueKind.Array&&bet.GetArrayLength()==2&&
                           bet[1].TryGetInt32(out int cap)&&cap>=amount)raceCaps[task]=cap;
                    }
                }
            }
        }catch(Exception ex){Steward.Self.Log.LogWarning("Cannot read coin costs for "+task+": "+ex.Message);}
        if(fees.Count==0&&prices.TryGetValue(task,out var known))fees[known.slot]=known.amount;
        if(items.Count>0)requiredItems[task]=items;
        return goldCache[task]=fees;
    }
    // Some slots have several price tiers, or an additional opening condition.
    // Never substitute the cheapest tier of a different card for this one.
    [HideFromIl2Cpp]
    static int MinimumFor(int task,int k,int baseCost,Func<int,Card> seated){
        int Rare(int pos)=>seated(pos)?.Rare??0;
        bool Luxury(int pos)=>seated(pos)!=null&&CardExtensions.GetTag(seated(pos),"wastefulness",false)>0;
        switch(task){
            case 5000102:return Rare(1) switch {2=>5,3=>8,4=>15,_=>0};
            case 5008005:return Rare(3) switch {1=>4,2=>8,3=>15,_=>0};
            case 5008148 when k==10:return Rare(9) is >=1 and <=4?Rare(9)*10:0;
            case 5010052:return Rare(4) is >=1 and <=4?Rare(4)*10:0;
            case 5004002:return seated(1)==null?0:CardExtensions.GetTag(seated(1),"salary",false);
            case 5006570:return seated(1)?.count is >=1 and <=3?seated(1).count:0;
            case 5000828 when Luxury(3)&&Rare(3)==4:return 20;
            case 5006725 when seated(2)!=null:return 10;
            case 5008012 when seated(5)!=null:return 15;
            case 5008196 when Luxury(4):case 5008209 when Luxury(3):
            case 5008210 when Luxury(3):case 5008211 when Luxury(3):return 16;
            default:return baseCost;
        }
    }
    [HideFromIl2Cpp]
    static bool NeedsPayment(int task,int k,bool optional,Dictionary<int,int> previous,Func<int,Card> seated){
        // A merchant's price slot selects a particular product. Last visit's
        // purchase must never be repeated, even if this slot has the same price.
        if(task is 5000056 or 5002010 or 5002011)return false;
        if(task==Muster)return k>=9&&k<=14&&seated(k-6)!=null&&CardExtensions.GetTag(seated(k-6),"army",false)>0;
        bool Luxury(int pos)=>seated(pos)!=null&&CardExtensions.GetTag(seated(pos),"wastefulness",false)>0;
        if(task==5002501&&k==2||task==5002502&&k==4)return Luxury(5);
        // The current gate takes precedence over an old, now incompatible
        // branch even if the UI still lets a coin stack enter that slot.
        if(task==5008178&&k==3)return seated(2)!=null;
        if(task==5008244&&k==3)return seated(2)!=null&&PlayerExtensions.GetCounter(Common.Player,7100003)<15;
        if((task==5008231||task==5008233)&&k==4)return seated(2)!=null&&seated(3)!=null;
        if(task==5010038&&k==2)return seated(1)!=null&&seated(3)==null;
        if(task==5010052&&k==5)return seated(3)==null&&seated(4)!=null;
        if(task==5008148&&k==10)return seated(9)!=null;
        if(task==5008250&&k==3&&seated(2)!=null||task==5008199&&k==3&&seated(4)!=null)return false;
        if((task==5008010||task==5008011)&&seated(5)!=null||task==5008012&&seated(6)!=null)return false;
        if(!optional||previous.TryGetValue(k,out int id)&&id==CoinId)return true;
        // Conditional requirements when a card already chosen by the player
        // turns an otherwise optional cost into an opening requirement.
        return task switch {
            5000828=>Luxury(3),
            5002009=>Luxury(3),
            5006122 or 5006123=>seated(3)!=null,
            5006151 when k==6=>seated(7)!=null,
            5008012=>seated(5)!=null,
            5008196=>Luxury(4),
            5008198=>Luxury(5),
            5008242 when k==6=>Luxury(5),
            _=>false
        };
    }
    [HideFromIl2Cpp]
    void PayMinimum(G g,P panel,Rite rite){
        Card Seated(int k)=>InSeat(panel,rite,k);
        bool muster=rite.id==Muster;
        int teams=0,paid=0;
        if(muster){
            for(int k=3;k<=8;k++){
                var unit=Seated(k);var money=Seated(k+6);
                if(unit==null||CardExtensions.GetTag(unit,"army",false)<=0)continue;
                teams++;
                if(money?.id==CoinId&&money.count==10)paid++;
            }
            if(teams==0){FinishManual(g,"缺可用部队");return;}
        }
        var slots=panel.Slots;
        S payment=null;int amount=0;
        for(int i=0;manualFees.Count!=0&&i<slots.Count;i++){
            var s=slots[i];if(!s||s.Slot==null||!s.gameObject.activeInHierarchy||s.Slot.is_enemy||s.Slot.open_adsorb)continue;
            int k=s.Index+1;
            if(!manualFees.TryGetValue(k,out int cost)||manualPaidSlots.Contains(k)||s.Current!=null||At(rite,k)!=null)continue;
            bool optional=s.Slot.is_empty&&s.Slot.is_key==0;
            if(!NeedsPayment(rite.id,k,optional,manualLast,Seated))continue;
            int due=MinimumFor(rite.id,k,cost,Seated);
            if(muster&&due!=10){FinishManual(g,"犒赏金额已变");return;}
            if(due<=0)continue;
            if(!payment||(!optional&&payment.Slot.is_empty)){payment=s;amount=due;}
        }
        if(!payment){
            if(muster){
                FinishManual(g,teams+"队 · "+(paid==teams?paid*10+"金":"已犒赏"+paid+"队"));
                return;
            }
            FinishManual(g,missingProp??(manualGold>0?(homePlaced>0?homePlaced+" 人 · ":"")+"已放 "+manualGold+" 金":
                propCount>0?"已补 "+propCount+" 件道具":manualFeedback));
            return;
        }
        var hand=Common.Player.cards;
        Card coins=null;long total=0;bool enough=false;
        // Use the shared scan only on this frame. When resuming, a player may
        // have merged or replaced a stack without changing the number of cards.
        bool quick=(BookHunt(rite.id)||PassId(rite.id)!=0)&&SameClickIndex(hand.Count);
        for(int i=0,n=quick?manualShortlist.Count:hand.Count;i<n;i++){
            var c=quick?manualShortlist[i]:hand[i];
            if(c==null||c.id!=CoinId||c.count<=0||!CardExtensions.IsHandCard(c))continue;
            var cc=c.gameObject?CC.SafeGetController(c):null;
            if(!HandViewFree(c,cc))continue;
            total+=c.count;
            if(c.count<amount||coins!=null&&coins.count<=c.count)continue;
            enough=true;
            if(payment.IsCardSatisified(c))coins=c;
        }
        if(coins==null){
            if(muster&&total<amount){
                FinishManual(g,teams+"队 · 差"+((teams-paid)*10-total)+"金");return;
            }
            FinishManual(g,total<amount?"金币不足 · 需 "+amount+" 金":!enough?"请先合并金币":"请检查付款槽");
            return;
        }
        if(!PaymentReady(g,coins))return;
        bool SameUnit()=>!muster||DeploymentOpen(g,panel,rite)&&formation.TryGetValue(payment.Index-5,out int unit)&&
            Seated(payment.Index-5)?.uid==unit&&NeedsPayment(Muster,payment.Index+1,true,manualLast,Seated);
        if(!SameUnit()){FinishManual(g,"布阵已变");return;}
        if(panel.Current?.Pointer!=homeRite||panel.slotPopsRunning||Seated(payment.Index+1)!=null)return;
        var source=CC.SafeGetController(coins);
        if(!source||source.slot!=null||source.card?.uid!=coins.uid||!CardExtensions.IsHandCard(coins)||
           coins.count<amount||!payment.IsCardSatisified(coins)){FinishManual(g,"请检查金币");return;}
        var exact=coins.count==amount?coins:source.CardSplit(amount);
        var purse=exact!=null&&exact.gameObject?CC.SafeGetController(exact):null;
        if(!purse||purse.slot!=null||purse.card?.uid!=exact.uid||exact.id!=CoinId||exact.count!=amount||
           panel.Current?.Pointer!=homeRite||Seated(payment.Index+1)!=null||!SameUnit()||!payment.IsCardSatisified(exact)){
            FinishManual(g,"请检查金币");return;
        }
        payment.DropCard(purse);
        if(payment.Current?.uid!=exact.uid||payment.Current.count!=amount){FinishManual(g,"请检查金币");return;}
        manualPaidSlots.Add(payment.Index+1);
        manualGold+=amount;
        if(muster){formation[payment.Index+1]=exact.uid;return;}
        if(rite.id==5002006&&payment.Index==2&&panel.slotPopsRunning){BookPaymentGreeting(panel,exact.uid);return;}
        if(manualFees.Count==1)FinishManual(g,missingProp??((homePlaced>0?homePlaced+" 人 · ":"")+"已放 "+manualGold+" 金"));
    }
}
public partial class Board {
    const int Hero=0;
    static readonly HashSet<int> excluded=new(){Hero};
    static string ExclusionPath=>System.IO.Path.Combine(BepInEx.Paths.ConfigPath,"DailySteward.exclude.txt");
    GameObject roster,menu;
    Text rosterTitle,exclusionCaption;
    Text rosterHelp,rosterNote;
    GameObject rosterReset;
    bool lockMode;
    IntPtr rosterOwner;
    int rosterDay;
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
    enum Deadline { Sudan, Suspicion }
    const int TimedSuspicion=2000680, SuspicionDays=7, MadnessId=2000326;
    [HideFromIl2Cpp]
    static bool HasHandStatus(Player p){
        var hand=p.cards;
        for(int i=0;hand!=null&&i<hand.Count;i++){
            var c=hand[i];
            if(c!=null&&(c.id==TimedSuspicion||c.id==MadnessId)&&CardExtensions.IsHandCard(c))return true;
        }
        return false;
    }
    [HideFromIl2Cpp]
    static int SudanDays(Player p)=>Math.Min(7,p.sudan_card_init_life);
    [HideFromIl2Cpp]
    void RefreshDeadlineCaptions(bool force){
        float now=Time.unscaledTime;
        if(force||sudanMessageUntil>0&&now>=sudanMessageUntil){
            sudanMessageUntil=0;
            int days=SudanDays(Common.Player);
            sudanReset.text=days>0?"重置苏丹卡 · "+days+" 天":"手中苏丹卡无期限";
        }
        if(force||suspicionMessageUntil>0&&now>=suspicionMessageUntil){
            suspicionMessageUntil=0;
            suspicionReset.text="重置猜忌 · "+SuspicionDays+" 天";
        }
    }
    // life counts elapsed days. A negative age is ignored by the game's deadline HUD.
    // Only touch existing cards in the player's hand, never the deck or the rule for future draws.
    [HideFromIl2Cpp]
    static int RefillDeadline(Player p,Deadline kind,out int found){
        found=0;
        var hand=p.cards;
        if(hand==null)return 0;
        bool suspicion=kind==Deadline.Suspicion;
        if(!suspicion&&SudanDays(p)<=0)return 0;
        int target=suspicion?0:p.sudan_card_init_life-SudanDays(p);
        var changes=new List<(Card card,int age)>();
        for(int i=0;i<hand.Count;i++){
            var c=hand[i];
            // The hidden policy tracker (2000672) is never a countdown card.
            if(c==null||c.data==null||c.id==2000672)continue;
            if(suspicion ? c.id!=TimedSuspicion : c.id==TimedSuspicion||c.data.type!="sudan")continue;
            if(!CardExtensions.IsHandCard(c))continue;
            var ctl=c.gameObject?CC.SafeGetController(c):null;
            if(ctl&&ctl.slot!=null)continue;
            found++;
            if(c.life<=target)continue;
            changes.Add((c,c.life));
        }
        int index=0;
        try{
            for(;index<changes.Count;index++){
                var c=changes[index].card;
                c.life=target;
                if(c.life!=target)throw new InvalidOperationException("Card age did not update");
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
    void RestoreDeadline(Deadline kind){
        var g=G.Inst;
        var p=Common.Player;
        if(!g||p==null||!g.isActiveAndEnabled||g.GameOver||!advancedMenu.activeInHierarchy)return;
        bool suspicion=kind==Deadline.Suspicion;
        var label=suspicion?suspicionReset:sudanReset;
        string name=suspicion?"猜忌":"苏丹卡";
        if(suspicion)suspicionMessageUntil=Time.unscaledTime+3;
        else sudanMessageUntil=Time.unscaledTime+3;
        if(running||homePending||modal.activeSelf||Time.unscaledTime<ignoreClockUntil||
           (g.NextRoundMask&&g.NextRoundMask.activeInHierarchy)||Busy(g)){
            label.text="请等操作结束后再试";return;
        }
        int days=suspicion?SuspicionDays:SudanDays(p);
        if(days<=0){label.text="手中苏丹卡无期限";return;}
        try{
            int n=RefillDeadline(p,kind,out int found);
            if(n==0){
                label.text=found==0?"手中没有"+name:name+"已是满期限";return;
            }
            refresh=0;
            g.RequestSavePlayer();
            label.text=n+" 张"+name+"已恢复至 "+days+" 天";
            Steward.Self.Log.LogInfo("Refill day="+p.round+" kind="+kind+" count="+n);
            try{
                if(suspicion)g.NeedUpdateHandCards=true;
                else g.UpdateSudanLife();
            }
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
            // AddSudanCard numbers the new card by the remaining deck size.
            // After a draw that number can already belong to another card.
            // The archive is one-based and retains spent cards as well.
            var tags=card.tag;
            if(tags==null)throw new InvalidOperationException("Missing Sultan tags");
            tags["sudan_pool_index"]=h+1;
            if(tags["sudan_pool_index"]!=h+1||!CardExtensions.IsHandCard(card))
                throw new InvalidOperationException("New Sultan card is not eligible for the hand");
            var game=G.Inst;
            int current=(uint)p.BagIndex<4?p.BagIndex:0;
            int bag=game&&Common.Global!=null&&Common.Global.isAutoClassify?game.AutoClassifyGetBagIndex(card):current;
            card.bag=(uint)bag<4?bag:current;
            card.life=node.card_vanishing-p.sudan_card_init_life;
            PlayerExtensions.AddCard(p,card);
            if(!InCards(p,card))throw new InvalidOperationException("Hand rejected Sultan card");
        }catch(Exception e){
            // A cards-changed listener can throw after insertion. Never remove
            // the history entry of an already committed card or retry its draw.
            if(card==null||!InCards(p,card)){
                if(pool.Count==n+1&&pool[n]?.id==id&&(card==null||pool[n].Pointer==card.Pointer))pool.RemoveAt(n);
                if(history.Count==h+1&&history[h]==id)history.RemoveAt(h);
                throw;
            }
            Steward.Self.Log.LogWarning("Sultan card already in hand after callback error: "+e);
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
        grantStatus.color=ivory;
        grantStatus.text=chosen?"点击下方按钮加入手牌":"新卡按本局规则倒计时";
    }
    [HideFromIl2Cpp]
    void BlockGrant(string reason){
        grantStatus.color=gold;
        grantStatus.text=reason;
        Steward.Self.Log.LogInfo("Sultan grant blocked: "+reason);
    }
    [HideFromIl2Cpp]
    void GiveSudan(){
        if(!grantMenu.activeInHierarchy||grantKind<0||grantGrade<0)return;
        var g=G.Inst;var p=Common.Player;
        float now=Time.unscaledTime;
        Steward.Self.Log.LogInfo("Sultan grant requested id="+SudanId(grantKind,grantGrade)+" day="+grantRound);
        if(now<nextGrant){BlockGrant("刚添加过，请稍后再点");return;}
        if(!g||!g.isActiveAndEnabled||g.GameOver||p==null||p.Pointer!=grantOwner||p.round!=grantRound){
            BlockGrant("存档或回合已变，请重开此页");return;
        }
        // 神圣的烙印 marks the endgame before the story actually stops the deck.
        if(p.disable_auto_gen_sudan_card){BlockGrant("剧情已暂停自动发牌");return;}
        if(running||homePending){BlockGrant("请等自动操作结束");return;}
        if(modal.activeSelf||now<ignoreClockUntil||(g.NextRoundMask&&g.NextRoundMask.activeInHierarchy)){
            BlockGrant("正在过回合，请稍后再试");return;
        }
        if(g.HasBagPanelShow()){BlockGrant("请先关闭背包整理窗口");return;}
        if(Busy(g)){BlockGrant("请先结束拖动、对话或结算");return;}
        // An idle event can stay open. Do not page away from the selected
        // slot, change its contents or submit anything on the player's behalf.
        bool inEvent=g.HasRitePanelShow();
        if(inEvent&&(!g.ritePanel||g.ritePanel.Current==null||g.ritePanel.slotPopsRunning)){
            BlockGrant("请等事件窗口准备好");return;
        }
        string added=sudanGrades[grantGrade]+sudanKinds[grantKind];
        Card card;
        try{card=GrantSudan(p,grantKind,grantGrade);}
        catch(Exception e){
            BlockGrant("添加失败，请查看模组日志");Steward.Self.Log.LogError(e);return;
        }
        // This card is committed. Never repeat the grant on a UI/save failure.
        nextGrant=now+.85f;
        Steward.Self.Log.LogInfo("Granted Sultan card "+card.id+" uid="+card.uid+" day="+p.round+" bag="+(card.bag+1));
        DrawGrant(true);
        grantAction.text="已添加"+added+" × 1";
        grantStatus.color=gold;
        grantStatus.text="已加入背包 "+(card.bag+1);
        try{PlayerExtensions.MarkCardGen(p,card);}
        catch(Exception e){Steward.Self.Log.LogWarning("Sultan card generation record: "+e);}
        try{g.UpdateSudanLife();}
        catch(Exception e){Steward.Self.Log.LogWarning("Sultan countdown display: "+e);}
        try{
            if(!inEvent&&p.BagIndex!=card.bag){
                var toggle=g.GetBagToggle(card.bag);
                if(toggle)toggle.isOn=true;
            }
        }catch(Exception e){Steward.Self.Log.LogWarning("Sultan bag switch: "+e);}
        try{
            g.PutCardOnTable(card);
        }catch(Exception e){
            Steward.Self.Log.LogWarning("Granted card display: "+e);
            grantStatus.text="请切到背包 "+(card.bag+1)+" 查看";
        }
        g.NeedUpdateHandCards=true;
        grantView=inEvent?null:card;
        grantFrame=Time.frameCount;
        grantViewUntil=Time.unscaledTime+1.8f;
        refresh=0;
        try{g.RequestSavePlayer();}
        catch(Exception e){
            grantStatus.text="已入背包 "+(card.bag+1)+"，请手动存档";
            Steward.Self.Log.LogError(e);
        }
    }
    // The bag may still be displaying the previous page's expanded group.
    // Wait for the native redraw, then reveal just this card once on the map.
    Card grantView;
    int grantFrame;
    float grantViewUntil;
    [HideFromIl2Cpp]
    void TickGrantView(float now){
        var card=grantView;
        grantView=null;
        try{
            var g=G.Inst;var p=Common.Player;
            if(now>=grantViewUntil||!Application.isFocused||!grantMenu.activeInHierarchy||
               !g||!g.isActiveAndEnabled||g.GameOver||p==null||p.Pointer!=grantOwner||p.round!=grantRound||
               running||homePending||modal.activeSelf||now<ignoreClockUntil||(g.NextRoundMask&&g.NextRoundMask.activeInHierarchy)||
               g.HasRitePanelShow()||g.HasCardInfoShow()||g.HasBagPanelShow()||Busy(g))return;
            // The tab toggle can change BagIndex on the following frame.
            if(Time.frameCount-grantFrame<2){grantView=card;return;}
            if(p.BagIndex!=card.bag)return;
            if(g.NeedUpdateHandCards){grantView=card;return;}
            var view=card.gameObject?CC.SafeGetController(card):null;
            if(!view){grantView=card;return;}
            if(view.slot!=null||view.card?.Pointer!=card.Pointer||!CardExtensions.IsCurrentHandCard(card))return;
            var hand=view.GetComponentInParent<gameplay::HandCardsController>();
            if(!hand||!hand.isActiveAndEnabled){grantView=card;return;}
            if(hand.CheckMove||hand.IsSticky)return;
            // ShowCard can leave a dense hand expanded at its old end. Use
            // the controller's left-to-right list, never the changing draw
            // order (sibling index) or the card's unsorted save position.
            var row=hand.children;
            var item=view.transform;
            for(int k=0;k<6&&item&&item.parent!=hand.transform;k++)item=item.parent;
            if(row!=null&&item&&item.parent==hand.transform){
                for(int i=0;i<row.Length;i++){
                    if(row[i]!=item)continue;
                    if(row.Length>1)hand.Range=i/(row.Length-1f);
                    Steward.Self.Log.LogInfo("Sultan card focus uid="+card.uid+" bag="+(card.bag+1)+" position="+(i+1)+"/"+row.Length);
                    return;
                }
            }
            grantView=card;
        }catch(Exception e){Steward.Self.Log.LogWarning("Sultan card preview: "+e.Message);}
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
        grantStatus.enableWordWrapping=false;grantStatus.enableAutoSizing=true;
        grantStatus.fontSizeMin=13;grantStatus.fontSizeMax=17;
        grantAction=LedgerButton(Node(t,"Give",48,238,ContentWidth,46),"",GiveSudan,true);
        grantButton=grantAction.transform.parent.GetComponent<Button>();
        grantButton.interactable=false;
        LedgerButton(Node(t,"Back",14,292,150,42),"返回",BackFromSettings,false);
        LedgerButton(Node(t,"Done",172,292,150,42),"关闭",()=>menu.SetActive(false),true);
        grantMenu.SetActive(false);
    }
    [HideFromIl2Cpp]
    void BuildSettings(){
        menu=Node(root.transform,"QuickSettings",0,0,0,0);
        var rt=menu.GetComponent<RectTransform>();
        rt.anchorMin=Vector2.zero;rt.anchorMax=Vector2.one;rt.offsetMin=rt.offsetMax=Vector2.zero;
        menu.AddComponent<Image>().color=new Color(0,0,0,.10f);
        menu.AddComponent<Button>().onClick.AddListener((UnityEngine.Events.UnityAction)(Action)(()=>menu.SetActive(false)));
        var pop=mainMenu=Node(menu.transform,"Menu",0,0,PanelWidth,503);
        PageHeading(pop,PanelWidth,"事务设置");
        LedgerButton(Node(pop.transform,"Order",12,52,ContentWidth,44),"清扫顺序",()=>{
            menu.SetActive(false);
            if(running||modal.activeSelf)return;
            settingsPage=0;DrawOrder();options.SetActive(true);
        },true,18);
        exclusionCaption=LedgerButton(Node(pop.transform,"Exclusions",12,101,ContentWidth,44),"排除人物   "+excluded.Count,()=>{
            menu.SetActive(false);OpenRoster();
        },true,18);
        LedgerButton(Node(pop.transform,"EquipmentLocks",12,150,ContentWidth,44),"装备锁",()=>{
            menu.SetActive(false);OpenRoster(true);
        },true,18);
        try{LoadPassSettings();}catch(Exception e){Steward.Self.Log.LogWarning(e.Message);}
        LedgerButton(Node(pop.transform,"Passes",12,199,ContentWidth,44),"用卡设置",()=>{
            DrawPassSettings();mainMenu.SetActive(false);passMenu.SetActive(true);
        },true,18);
        LedgerButton(Node(pop.transform,"DailyOptions",12,248,ContentWidth,44),"提醒与剧情",()=>{
            mainMenu.SetActive(false);dailyMenu.SetActive(true);
        },true,18);
        LedgerButton(Node(pop.transform,"ThoughtSettings",12,297,ContentWidth,44),"俺寻思",()=>{
            DrawThoughtSettings();mainMenu.SetActive(false);thoughtMenu.SetActive(true);
        },true,18);
        LedgerButton(Node(pop.transform,"Shortcuts",12,346,ContentWidth,44),"快捷键",OpenShortcuts,true,18);
        Trim(pop,16,398,PanelWidth-32,1,brass);
        Trim(pop,PanelWidth/2,398,5,5,gold,0,1,true);
        LedgerButton(Node(pop.transform,"ResetPosition",12,407,ContentWidth,38),"恢复面板默认位置",ResetPosition,false,16);
        LedgerButton(Node(pop.transform,"Advanced",12,452,ContentWidth,38),"高级功能",ShowAdvanced,false,16);
        BuildThoughtSettings();
        BuildShortcuts();
        advancedMenu=Node(menu.transform,"AdvancedSettings",0,0,310,351);
        PageHeading(advancedMenu,310,"高级功能");
        var a=advancedMenu.transform;
        Label(Node(a,"Notice",12,46,286,34),"以下操作会直接修改当前存档",16,gold,Anchor.Center);
        sudanReset=LedgerButton(Node(a,"RestoreSudan",12,86,286,43),"重置苏丹卡",()=>RestoreDeadline(Deadline.Sudan),false);
        suspicionReset=LedgerButton(Node(a,"RestoreSuspicion",12,135,286,43),"重置猜忌",()=>RestoreDeadline(Deadline.Suspicion),false);
        LedgerButton(Node(a,"AddSudan",12,184,286,43),"添加苏丹卡",()=>{
            var p=Common.Player;if(p==null)return;
            grantOwner=p.Pointer;grantRound=p.round;
            DrawGrant(true);advancedMenu.SetActive(false);grantMenu.SetActive(true);
        },false);
        BuildMadnessControls();
        LedgerButton(Node(a,"Back",12,295,138,42),"返回",BackFromSettings,false);
        LedgerButton(Node(a,"Done",160,295,138,42),"完成",()=>menu.SetActive(false),true);
        advancedMenu.SetActive(false);
        BuildGrantMenu();
        dailyMenu=Node(menu.transform,"DailySettings",0,0,350,704);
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
                if(entry==Steward.remindMadness||entry==Steward.remindSuspicion){page=0;refresh=0;}
            });
            Draw();
        }
        Switch(52,"过回合确认",Steward.confirm);
        Switch(100,"无人可派时免提醒",Steward.filter);
        Switch(148,"疯狂提醒",Steward.remindMadness);
        Switch(196,"苏丹的猜忌提醒",Steward.remindSuspicion);
        Switch(244,"浴场快进",Steward.fastBath);
        Switch(292,"治理家业快进",Steward.fastHome);
        Switch(340,"书店、淘书、藏书室快进",Steward.fastBooks);
        Switch(388,"上朝快进（含贝姬领赏）",Steward.fastCourt);
        Switch(436,"天文台、挂毯长廊快进",Steward.fastFacilities);
        Switch(484,"皇家图书馆等 7 项快进",Steward.fastJobs);
        // The preloader reads this shared setting before any plugin starts.
        // Keep existing preferences and change only the console, never disk logging.
        if(ConfigFile.CoreConfig.TryGetEntry<bool>("Logging.Console","Enabled",out var console))
            Switch(532,"框架日志窗口（重启生效）",console);
        Label(Node(d,"Note",12,578,326,62),"7 项日常自动掷骰，不花钱、不重投\n保留最后的对勾、特殊剧情和选项",16,muted,Anchor.Center);
        LedgerButton(Node(d,"Back",12,648,158,44),"返回",BackFromSettings,false);
        LedgerButton(Node(d,"Done",180,648,158,44),"完成",()=>menu.SetActive(false),true);
        dailyMenu.SetActive(false);
        passMenu=Node(menu.transform,"PassSettings",0,0,310,310);
        PageHeading(passMenu,310,"用卡设置");
        var t=passMenu.transform;
        bathSwitch=SettingRow(Node(t,"Bath",12,52,286,42),"洗浴金卡",()=>{TogglePass(5001501);DrawPassSettings();});
        bookSwitch=SettingRow(Node(t,"Books",12,100,286,42),"借书证",()=>{TogglePass(5002006);DrawPassSettings();});
        goldSwitch=SettingRow(Node(t,"Fallback",12,148,286,42),"无卡或关闭用卡时",()=>{ToggleVisitGold();DrawPassSettings();});
        Label(Node(t,"Note",10,194,290,55),"此处付金选项只管清扫\n一键上人按卡槽最低金额放钱",16,muted,Anchor.Center);
        LedgerButton(Node(t,"Back",12,256,138,42),"返回",BackFromSettings,false);
        LedgerButton(Node(t,"Done",160,256,138,42),"完成",()=>menu.SetActive(false),true);
        passMenu.SetActive(false);
        menu.SetActive(false);
    }
    [HideFromIl2Cpp]
    void ShowAdvanced(){
        if(Common.Player==null)return;
        RefreshDeadlineCaptions(true);
        OpenMadness();
        mainMenu.SetActive(false);grantMenu.SetActive(false);advancedMenu.SetActive(true);
    }
    [HideFromIl2Cpp]
    void BackFromSettings(){
        if(modal.activeSelf)return;
        if(CancelShortcutCapture())return;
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
    // Consume only Escape (and the requested key during rebinding) before Unity's Cancel action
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
            if(editShortcut>=0||mutedKey!=Key.None)CaptureShortcutEvent(keyboard,evt);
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
            if(!Application.isFocused){escapeHeld=escapeQueued=false;mutedKey=Key.None;CancelShortcutCapture();return;}
            if(!InSettings()){
                CancelShortcutCapture();
                escapeQueued=false;
                if(!escapeHeld&&(usePolling||mutedKey==Key.None))StopSettingsInput();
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
        editShortcut=-1;capturedKey=mutedKey=Key.None;
        if(escapeListener==null)return;
        try{Inputs.onEvent-=escapeListener;escapeListener=null;}
        catch(Exception ex){usePolling=true;Steward.Self.Log.LogWarning("Settings input cleanup: "+ex.Message);}
    }
    public void OnDestroy(){RestoreCourtSpeed();StopSettingsInput();ReleaseShortcuts();}
    [HideFromIl2Cpp]
    void OpenSettings(){
        if(running||homePending||modal.activeSelf||options.activeSelf||roster.activeSelf)return;
        if(Common.Player==null)return;
        passMenu.SetActive(false);dailyMenu.SetActive(false);grantMenu.SetActive(false);advancedMenu.SetActive(false);
        shortcutMenu.SetActive(false);
        thoughtMenu.SetActive(false);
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
        rosterHelp=Label(Node(body.transform,"Help",24,52,692,45),"",18,ivory,Anchor.Center);
        for(int i=0;i<personRows.Length;i++){
            int row=i;
            personButtons[i]=Node(body.transform,"Person",24+350*(i%2),104+62*(i/2),342,53);
            personRows[i]=LedgerButton(personButtons[i],"",()=>TogglePerson(row),true,17);
            personRows[i].alignment=Anchor.MidlineRight;
            var name=rosterNames[i]=Label(Node(personButtons[i].transform,"Name",22,0,224,53),"",19,ivory,Anchor.MidlineLeft);
            name.enableWordWrapping=false;name.overflowMode=TextOverflowModes.Ellipsis;hudLabels.Add(name);
        }
        Trim(body,24,486,692,1,brass);Trim(body,370,486,5,5,gold,0,1,true);
        rosterNote=Label(Node(body.transform,"Note",0,494,740,44),"",17,muted,Anchor.Center);
        LedgerButton(Node(body.transform,"Prev",24,550,132,46),"上一页",()=>{rosterPage--;DrawRoster();},false);
        LedgerButton(Node(body.transform,"Next",166,550,132,46),"下一页",()=>{rosterPage++;DrawRoster();},false);
        rosterReset=Node(body.transform,"Reset",308,550,190,46);
        LedgerButton(rosterReset,"只排除主角",()=>{if(!lockMode)SavePeople(new HashSet<int>{Hero});},false);
        LedgerButton(Node(body.transform,"Back",508,550,98,46),"返回",BackFromSettings,false);
        LedgerButton(Node(body.transform,"Close",616,550,98,46),"完成",()=>roster.SetActive(false),true);
        roster.SetActive(false);
    }
    [HideFromIl2Cpp]
    static Dictionary<int,Card> RosterCards(Player p,bool locks){
        var map=new Dictionary<int,Card>();
        void Include(Card c){
            if(c==null||!CardExtensions.IsChar(c)||locks&&(c.uid<=0||!CardExtensions.IsHandCard(c)))return;
            int key=locks?c.uid:PersonKey(c);
            if(!map.ContainsKey(key))map.Add(key,c);
        }
        var cards=p.cards;
        for(int i=0;i<cards.Count;i++)if(cards[i]!=null&&CardExtensions.IsHandCard(cards[i]))Include(cards[i]);
        var rites=p.rites;
        for(int i=0;rites!=null&&i<rites.Count;i++){
            var r=rites[i];if(r==null||!r.is_show||r.IsCleaned||r.cards==null)continue;
            var defs=r.data?.cards_slot;
            for(int j=0;j<r.cards.Count;j++){
                string k="s"+(j+1);
                if(defs==null||!defs.ContainsKey(k))continue;
                var slot=defs[k];
                if(slot!=null&&!slot.is_enemy&&(!slot.open_adsorb||locks&&FixedDressRole(r,j,r.cards[j])))
                    Include(r.cards[j]);
            }
        }
        return map;
    }
    [HideFromIl2Cpp]
    void OpenRoster(bool locks=false){
        var p=Common.Player;
        if(running||homePending||modal.activeSelf||options.activeSelf||p==null)return;
        lockMode=locks;rosterOwner=p.Pointer;rosterDay=p.round;
        rosterReset.SetActive(!locks);
        rosterHelp.text=locks?"点击人物锁定或解锁。一键卸装和全队穿装都会跳过已锁定的人物。":
            "点击人物切换状态。一键上人和清扫都会跳过已排除的人物。";
        var cards=RosterCards(p,locks);
        var map=new Dictionary<int,string>();
        foreach(var entry in cards){
            int id=entry.Key;var c=entry.Value;
            string name=Regex.Replace(CardExtensions.GetName(c)??c.data?.name??id.ToString(),"<[^>]*>","").Trim();
            map[id]=name.Length>10?name.Substring(0,9)+"…":name;
        }
        if(!locks){
            map[Hero]="主角";
            foreach(int id in excluded)if(!map.ContainsKey(id))map[id]="未在队 · "+id;
        }
        var duplicate=locks?new HashSet<string>(map.Values.GroupBy(n=>n).Where(x=>x.Count()>1).Select(x=>x.Key)):null;
        members.Clear();
        foreach(var entry in map.OrderBy(x=>locks?(UnequipLocked(p,cards[x.Key])?0:1):
                x.Key==Hero?0:excluded.Contains(x.Key)?1:2).ThenBy(x=>x.Key))
            members.Add((entry.Key,locks&&duplicate.Contains(entry.Value)?entry.Value+" · "+entry.Key:entry.Value));
        rosterPage=0;DrawRoster();roster.SetActive(true);
    }
    [HideFromIl2Cpp]
    void DrawRoster(){
        var p=Common.Player;
        if(p==null||p.Pointer!=rosterOwner||p.round!=rosterDay){roster.SetActive(false);return;}
        var cards=lockMode?RosterCards(p,true):null;
        int pages=Math.Max(1,(members.Count+11)/12);
        rosterPage=(rosterPage+pages)%pages;
        rosterTitle.text=(lockMode?"装备锁    已锁 "+cards.Values.Count(c=>UnequipLocked(p,c))+" 人":"排除人物")+
            "    "+(rosterPage+1)+" / "+pages;
        rosterNote.text=lockMode?(cards.Count==0?"当前没有可锁定的人物":"也可双击手牌中的人物卡。金锁表示已锁定，仍可手动换装。"):
            "可照常手动放人。按角色类型保存，所有存档共用。";
        for(int i=0;i<12;i++){
            int j=rosterPage*12+i;
            bool seen=j<members.Count&&(!lockMode||cards.ContainsKey(members[j].key));
            personButtons[i].SetActive(seen);
            if(!seen)continue;
            var m=members[j];bool skip=lockMode?UnequipLocked(p,cards[m.key]):excluded.Contains(m.key);
            rosterNames[i].text=m.name;
            if(lockMode){
                rosterNames[i].color=skip?gold:ivory;
                personRows[i].text=skip?"已锁定":"未锁定";
                SetChoice(personRows[i],skip);
                if(skip)personRows[i].color=gold;
                continue;
            }
            rosterNames[i].color=skip?muted:ivory;
            personRows[i].text=skip?"已排除":"可派遣";
            SetChoice(personRows[i],!skip);
            if(!skip)personRows[i].color=gold;
        }
    }
    [HideFromIl2Cpp]
    void TogglePerson(int row){
        if(!roster.activeSelf||row<0||row>=12||rosterPage*12+row>=members.Count)return;
        int key=members[rosterPage*12+row].key;
        if(lockMode){
            var p=Common.Player;var g=G.Inst;
            if(p==null||p.Pointer!=rosterOwner||p.round!=rosterDay){roster.SetActive(false);return;}
            if(!g||g.GameOver||!g.isActiveAndEnabled||running||homePending||modal.activeSelf||g.CurrentDrag!=null||
               g.riteSettling||(g.riteResultPanel&&g.riteResultPanel.isActiveAndEnabled)||
               (g.NextRoundMask&&g.NextRoundMask.activeInHierarchy))return;
            if(!RosterCards(p,true).TryGetValue(key,out var person)){DrawRoster();return;}
            if(!SaveEquipmentLock(p,person)){rosterNote.text="锁定保存失败，请重试";return;}
            DrawRoster();refresh=0;dressUntil=0;
            (AppDomain.CurrentDomain.GetData("local.sultan.handorder.lockChanged") as Action<Card>)?.Invoke(person);
            return;
        }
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
        float x=right+Math.Max(390,size.x)<=area.x?right:point.x-size.x-10;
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
        foreach(var page in new[]{mainMenu,passMenu,dailyMenu,advancedMenu,grantMenu,shortcutMenu,thoughtMenu}){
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

// Only a player's explicit choices can override the game's UI keyboard map.
// Never replace a composite, a gamepad binding, a mouse click, or a save file.
public partial class Board {
    static readonly (string id,string title,string action,Key original)[] commands={
        ("BagSwitch","切换背包","BagSwitch",Key.Tab),
        ("Bag1","背包 1","Bag1",Key.Digit1),("Bag2","背包 2","Bag2",Key.Digit2),
        ("Bag3","背包 3","Bag3",Key.Digit3),("Bag4","背包 4","Bag4",Key.Digit4),
        ("BagOpen","打开背包","BagOpen",Key.B),
        ("NextDay","下一天","NextDay",Key.None),
        ("Sort","排序","Sort",Key.O),("IThink","俺寻思","IThink",Key.Z),
        ("ShowCardInfo","查看卡牌","ShowCardInfo",Key.X),("Notes","笔记","Notes",Key.I),
        ("RestoreRite","沿用上次安排","RestoreRite",Key.R),("Help","帮助","Help",Key.Slash),
        ("SubmitSpace","确认与继续 1","Submit",Key.Space),("SubmitEnter","确认与继续 2","Submit",Key.Enter),
        ("MapUp","地图上移","MapMove",Key.W),("MapDown","地图下移","MapMove",Key.S),
        ("MapLeft","地图左移","MapMove",Key.A),("MapRight","地图右移","MapMove",Key.D),
        ("ZoomUp","地图缩放（原 Q）","MapZoom",Key.Q),("ZoomDown","地图缩放（原 E）","MapZoom",Key.E)
    };
    const int DayKey=6;
    static readonly int[] keyboardPages={0,7,15,21};
    static readonly string[] keyboardTitles={"背包与回合","常用操作","地图"};
    static readonly Key[] bindKeys=Enumerable.Range((int)Key.Space,(int)Key.Digit0-(int)Key.Space+1)
        .Concat(Enumerable.Range((int)Key.Numpad0,10)).Concat(Enumerable.Range((int)Key.F1,12))
        .Concat(new[]{(int)Key.Home,(int)Key.End,(int)Key.Insert}).Select(n=>(Key)n).ToArray();
    static readonly Dictionary<string,Key> keyPaths=bindKeys.ToDictionary(KeyPath,k=>k,StringComparer.OrdinalIgnoreCase);
    static string KeyPath(Key key){
        if(key==Key.None)return "";
        string name=key.ToString();
        if(name.StartsWith("Digit",StringComparison.Ordinal))name=name.Substring(5);
        return "<Keyboard>/"+char.ToLowerInvariant(name[0])+name.Substring(1);
    }
    static string KeyCaption(string path){
        if(string.IsNullOrEmpty(path))return "未绑定";
        if(!keyPaths.TryGetValue(path,out var key))return path.Substring(path.LastIndexOf('/')+1);
        return key switch {
            Key.Space=>"空格",Key.Enter=>"回车",Key.Backquote=>"\u0060",Key.Quote=>"'",
            Key.Slash=>"/",Key.Backslash=>"\\",Key.Semicolon=>";",Key.Period=>".",Key.Comma=>",",
            Key.LeftBracket=>"[",Key.RightBracket=>"]",Key.Minus=>"-",Key.Equals=>"=",
            _=>key.ToString().Replace("Digit","").Replace("Numpad","小键盘 ")
        };
    }
    // null follows the game, Key.None explicitly unbinds a keyboard path.
    static string EncodeShortcuts(Key?[] values)=>string.Join(",",Enumerable.Range(0,values.Length)
        .Where(i=>values[i].HasValue).Select(i=>commands[i].id+"="+values[i].Value));
    static Key?[] DecodeShortcuts(string text){
        var values=new Key?[commands.Length];
        foreach(string entry in (text??"").Split(',')){
            string[] pair=entry.Split('=');
            if(pair.Length!=2)continue;
            int i=Array.FindIndex(commands,c=>c.id==pair[0]);
            if(i<0||!Enum.TryParse<Key>(pair[1],out var key)||key.ToString()!=pair[1])continue;
            if(key==Key.None?i!=DayKey:bindKeys.Contains(key))values[i]=key;
        }
        return values;
    }
    sealed class KeySlot {
        internal GameInputMap map;
        internal int index,command;
        internal string action,path,initial,last;
        internal string Desired(Key? k)=>k.HasValue?KeyPath(k.Value):initial;
        internal string Effective(Key? k)=>Desired(k)??path;
        internal void Write(string value){
            if(last==value)return;
            var binding=map.bindings[index];
            if(binding.action!=action||binding.path!=path||binding.overridePath!=last)
                throw new InvalidOperationException("Game binding changed outside the shortcut menu");
            var change=new GameInputBinding{overridePath=value,overrideProcessors=binding.overrideProcessors,
                overrideInteractions=binding.overrideInteractions};
            Rebind.ApplyBindingOverride(map,index,change);
            last=value;
            if(map.bindings[index].overridePath!=value)throw new InvalidOperationException("Keyboard override rejected");
        }
    }
    sealed class ShortcutMap {
        internal GameInputAsset asset;
        internal List<KeySlot> slots=new();
        internal HashSet<string> reserved=new(StringComparer.OrdinalIgnoreCase);
        internal static ShortcutMap Read(GameInputAsset asset){
            if(!asset)return null;
            var map=asset.FindActionMap("UI",false);
            if(map==null||map.FindAction("BagSwitch",false)==null||map.FindAction("Bag1",false)==null||
               map.FindAction("NextDay",false)==null)return null;
            var result=new ShortcutMap{asset=asset};
            var list=map.bindings;
            for(int j=0;j<list.Count;j++){
                var b=list[j];var path=b.path;
                if(path==null||!path.StartsWith("<Keyboard>/",StringComparison.OrdinalIgnoreCase))continue;
                string action=b.action;
                // The keyboard confirm keys also advance ordinary dialogue.
                string id=action=="PopJump"?"Submit":action;
                int row=Array.FindIndex(commands,c=>c.original!=Key.None&&c.action==id&&
                    string.Equals(KeyPath(c.original),path,StringComparison.OrdinalIgnoreCase));
                if(row<0){
                    if(!string.IsNullOrEmpty(b.effectivePath))result.reserved.Add(b.effectivePath);
                    continue;
                }
                result.slots.Add(new KeySlot{map=map,index=j,command=row,action=action,path=path,
                    initial=b.overridePath,last=b.overridePath});
            }
            return result;
        }
        internal bool Available(int i)=>i==DayKey||slots.Any(s=>s.command==i&&s.action==commands[i].action);
        internal string Check(Key?[] values){
            for(int i=0;i<values.Length;i++){
                if(!values[i].HasValue)continue;
                if(!Available(i))return "找不到「"+commands[i].title+"」的原版键位";
                if(values[i]==Key.None)continue;
                string path=KeyPath(values[i].Value);
                if(reserved.Contains(path))return "此键另有游戏用途，请换一个键";
                if(i==DayKey&&(values[i]==Key.Enter||values[i]==Key.Space))
                    return "请为下一天选择独立按键";
                var conflict=slots.FirstOrDefault(s=>s.command!=i&&
                    string.Equals(s.Effective(values[s.command]),path,StringComparison.OrdinalIgnoreCase));
                if(conflict!=null)return "与「"+commands[conflict.command].title+"」冲突，请先改开";
            }
            return null;
        }
    }
    readonly List<ShortcutMap> shortcutMaps=new();
    Key?[] bindings;
    IntPtr keysOwner,keysAsset;
    bool keysApplied,hasKeyOverrides;
    float nextKeyCheck;
    string keyError;
    void LoadShortcuts(){
        bindings=DecodeShortcuts(Steward.shortcuts.Value);
        hasKeyOverrides=bindings.Any(b=>b.HasValue);
        editShortcut=-1;capturedKey=mutedKey=Key.None;
        nextKeyCheck=0;
    }
    // PlayerInput may have a private copy while the game's action references
    // still use the original asset. Resolve both once per game scene.
    bool EnsureShortcuts(){
        var game=G.Inst;
        if(!game||!game.isActiveAndEnabled||game.GameOver||Common.Player==null)return false;
        var input=GameApplication.input;
        var player=input?input.PlayerInput:null;
        var asset=player?player.actions:null;
        IntPtr id=asset?asset.Pointer:IntPtr.Zero;
        if(keysOwner==game.Pointer&&keysAsset==id&&shortcutMaps.Count>0&&shortcutMaps.All(m=>m.asset))
            return keysApplied;
        ReleaseShortcuts();
        var primary=ShortcutMap.Read(asset);
        if(primary!=null)shortcutMaps.Add(primary);
        var loaded=Resources.FindObjectsOfTypeAll<GameInputAsset>();
        for(int i=0;i<loaded.Length;i++){
            var original=loaded[i];
            if(!original||original.Pointer==id||original.name!="InputActions")continue;
            var source=ShortcutMap.Read(original);
            if(source!=null)shortcutMaps.Add(source);
        }
        if(shortcutMaps.Count==0){keyError="尚未读取到游戏键位";return false;}
        keysOwner=game.Pointer;keysAsset=id;
        keyError=ApplyShortcuts(bindings,false);
        keysApplied=keyError==null;
        return keysApplied;
    }
    void ReleaseShortcuts(){
        keysApplied=false;keysOwner=keysAsset=IntPtr.Zero;
        foreach(var group in shortcutMaps)if(group.asset)
            foreach(var slot in group.slots)if(slot.last!=slot.initial){
                try{slot.Write(slot.initial);}
                catch(Exception e){Steward.Self.Log.LogWarning("Keyboard restore: "+e.Message);}
            }
        shortcutMaps.Clear();
    }
    string ApplyShortcuts(Key?[] proposed,bool save){
        if(shortcutMaps.Count==0)return "请等游戏键位加载完毕";
        foreach(var group in shortcutMaps){
            var conflict=group.Check(proposed);
            if(conflict!=null)return conflict;
        }
        var undo=new List<(KeySlot slot,string prior)>();
        var config=Steward.shortcuts;
        string old=config.Value;
        try{
            foreach(var group in shortcutMaps)foreach(var slot in group.slots){
                string value=slot.Desired(proposed[slot.command]);
                if(value==slot.last)continue;
                undo.Add((slot,slot.last));slot.Write(value);
            }
            if(save)config.Value=EncodeShortcuts(proposed);
            bindings=proposed;keysApplied=true;keyError=null;
            hasKeyOverrides=bindings.Any(b=>b.HasValue);
            return null;
        }catch(Exception e){
            if(config.Value!=old)try{config.Value=old;}catch{}
            for(int i=undo.Count-1;i>=0;i--){
                try{undo[i].slot.Write(undo[i].prior);}
                catch(Exception ex){Steward.Self.Log.LogWarning("Keyboard rollback: "+ex.Message);}
            }
            Steward.Self.Log.LogWarning("Keyboard change: "+e.Message);
            return "修改未完成，请重开设置检查";
        }
    }
    GameObject shortcutMenu;
    readonly GameObject[] shortcutRows=new GameObject[commands.Length];
    readonly Text[] bindingLabels=new Text[commands.Length];
    Text shortcutHelp,shortcutHeading,resetKeys;
    int editShortcut=-1,keyPage;
    Key capturedKey,mutedKey;
    float resetKeysUntil;
    void BuildShortcuts(){
        LoadShortcuts();
        shortcutMenu=Node(menu.transform,"ShortcutSettings",0,0,390,602);
        shortcutHeading=PageHeading(shortcutMenu,390,"原版快捷键");
        var t=shortcutMenu.transform;
        for(int p=0;p<keyboardTitles.Length;p++){
            for(int i=keyboardPages[p];i<keyboardPages[p+1];i++){
                int row=i;
                var area=shortcutRows[i]=Node(t,commands[i].id,12,52+44*(i-keyboardPages[p]),366,39);
                var label=bindingLabels[i]=SettingRow(area,commands[i].title,()=>{
                    if(shortcutMaps.Count==0||!shortcutMaps[0].Available(row)){
                        DrawShortcuts("未找到对应的游戏键位");return;
                    }
                    editShortcut=editShortcut==row?-1:row;capturedKey=Key.None;DrawShortcuts();
                });
                label.rectTransform.offsetMin=new Vector2(187,0);
            }
        }
        shortcutHelp=Label(Node(t,"Status",8,405,374,31),"",16,gold,Anchor.Center);
        Label(Node(t,"Keys",10,438,370,44),"点一项后按单键，Esc 取消\n退格键还原该项，Delete 解除绑定",15,muted,Anchor.Center);
        LedgerButton(Node(t,"Prev",12,492,114,42),"上一页",()=>TurnKeys(-1),false,16);
        LedgerButton(Node(t,"Next",138,492,114,42),"下一页",()=>TurnKeys(1),false,16);
        resetKeys=LedgerButton(Node(t,"Defaults",264,492,114,42),"全部还原",ResetShortcuts,false,16);
        LedgerButton(Node(t,"Back",12,546,178,44),"返回",()=>{editShortcut=-1;BackFromSettings();},false);
        LedgerButton(Node(t,"Done",200,546,178,44),"完成",()=>{editShortcut=-1;menu.SetActive(false);},true);
        shortcutMenu.SetActive(false);
    }
    void OpenShortcuts(){
        editShortcut=-1;capturedKey=Key.None;keyPage=0;
        try{EnsureShortcuts();}catch(Exception e){KeyFailure(e);}
        mainMenu.SetActive(false);shortcutMenu.SetActive(true);DrawShortcuts();
    }
    void TurnKeys(int step){
        editShortcut=-1;capturedKey=Key.None;
        keyPage=(keyPage+keyboardTitles.Length+step)%keyboardTitles.Length;DrawShortcuts();
    }
    void DrawShortcuts(string notice=null){
        resetKeysUntil=0;resetKeys.text="全部还原";
        shortcutHeading.text=keyboardTitles[keyPage]+" · 快捷键  "+(keyPage+1)+"/"+keyboardTitles.Length;
        var live=shortcutMaps.FirstOrDefault();
        for(int i=0;i<bindings.Length;i++){
            bool visible=i>=keyboardPages[keyPage]&&i<keyboardPages[keyPage+1];
            shortcutRows[i].SetActive(visible);
            if(!visible)continue;
            var label=bindingLabels[i];
            bool editing=editShortcut==i;
            var slot=live?.slots.FirstOrDefault(s=>s.command==i&&s.action==commands[i].action);
            string current=i==DayKey?KeyPath(keysApplied?bindings[i]??Key.None:Key.None):slot?.last??slot?.path;
            label.text=editing?"请按键…":live==null||!live.Available(i)?"不可用":KeyCaption(current);
            SetChoice(label,editing);
            if(!editing)label.color=keysApplied&&bindings[i].HasValue?gold:ivory;
        }
        shortcutHelp.text=notice??keyError??(editShortcut<0?"金色为自定义键位，修改立即保存":"正在设置「"+commands[editShortcut].title+"」");
    }
    void ResetShortcuts(){
        if(!bindings.Any(b=>b.HasValue)){DrawShortcuts("当前已是原版键位");return;}
        bool confirmed=Time.unscaledTime<resetKeysUntil;
        editShortcut=-1;capturedKey=Key.None;
        if(!confirmed){
            DrawShortcuts("再点一次将还原全部三页的键位");
            resetKeys.text="确认还原";resetKeysUntil=Time.unscaledTime+4;return;
        }
        DrawShortcuts(ApplyShortcuts(new Key?[commands.Length],true)??"已还原原版键位");
    }
    bool CancelShortcutCapture(){
        if(editShortcut<0)return false;
        editShortcut=-1;capturedKey=Key.None;
        if(shortcutMenu&&shortcutMenu.activeInHierarchy)DrawShortcuts();
        return true;
    }
    void SaveShortcut(Key key){
        int index=editShortcut;
        if(index<0)return;
        var next=(Key?[])bindings.Clone();
        if(key==Key.Backspace||key==commands[index].original||index==DayKey&&key==Key.Delete)next[index]=null;
        else next[index]=key==Key.Delete?Key.None:key;
        var conflict=ApplyShortcuts(next,true);
        if(conflict!=null){DrawShortcuts(conflict);return;}
        editShortcut=-1;
        DrawShortcuts(commands[index].title+(next[index].HasValue?" · 已保存":" · 已还原"));
    }
    // Only mute the key being rebound, including repeats until it is released.
    // The game continues to receive all other keys, modifiers and pointer events.
    static unsafe bool ReadBindPress(Keyboard keyboard,Key code,InputEventPtr evt,bool held){
        var key=keyboard[code];
        if(!held&&key.isPressed)return false;
        var state=UnityEngine.InputSystem.InputControlExtensions.GetStatePtrFromStateEvent(key,evt);
        if(state==null)return held;
        if(key.ReadUnprocessedValueFromState(state)<.5f)return false;
        key.WriteValueIntoState(0f,state);
        return true;
    }
    void CaptureShortcutEvent(Keyboard keyboard,InputEventPtr evt){
        if(!Application.isFocused)return;
        if(mutedKey!=Key.None){
            if(ReadBindPress(keyboard,mutedKey,evt,true))return;
            mutedKey=Key.None;
        }
        if(editShortcut<0||!shortcutMenu.activeInHierarchy||capturedKey!=Key.None||SystemModifier(keyboard))return;
        if(ReadBindPress(keyboard,Key.Backspace,evt,false))capturedKey=Key.Backspace;
        else if(ReadBindPress(keyboard,Key.Delete,evt,false))capturedKey=Key.Delete;
        else foreach(var code in bindKeys){
            if(ReadBindPress(keyboard,code,evt,false)){capturedKey=code;break;}
        }
        mutedKey=capturedKey;
    }
    static bool SystemModifier(Keyboard k)=>k.altKey.isPressed||k.leftMetaKey.isPressed||k.rightMetaKey.isPressed;
    static Key PollShortcut(Keyboard k){
        if(k.backspaceKey.wasPressedThisFrame)return Key.Backspace;
        if(k.deleteKey.wasPressedThisFrame)return Key.Delete;
        foreach(var code in bindKeys)if(k[code].wasPressedThisFrame)return code;
        return Key.None;
    }
    void KeyFailure(Exception error){
        editShortcut=-1;capturedKey=Key.None;keysApplied=false;keysOwner=IntPtr.Zero;
        nextKeyCheck=Time.unscaledTime+8;
        keyError="键位读取失败，请重开设置";
        if(shortcutMenu&&shortcutMenu.activeInHierarchy)DrawShortcuts();
        Steward.Self.Log.LogWarning("Keyboard settings: "+error.Message);
    }
    void TickShortcuts(){
        try{
            if(!Application.isFocused)return;
            if(shortcutMenu.activeInHierarchy){
                if(resetKeysUntil!=0&&Time.unscaledTime>=resetKeysUntil)DrawShortcuts();
                if(editShortcut<0)return;
                var k=Keyboard.current;
                if(k==null)return;
                var key=capturedKey;capturedKey=Key.None;
                if(key==Key.None)key=PollShortcut(k);
                if(key==Key.None||SystemModifier(k))return;
                if(k.ctrlKey.isPressed||k.shiftKey.isPressed){DrawShortcuts("原版键位请使用单键");return;}
                SaveShortcut(key);return;
            }
            if(!hasKeyOverrides)return;
            if(Time.unscaledTime>=nextKeyCheck){
                nextKeyCheck=Time.unscaledTime+1;
                EnsureShortcuts();
            }
            if(!keysApplied||!bindings[DayKey].HasValue||watchingSettings||modal.activeSelf||InSettings())return;
            var kb=Keyboard.current;
            if(kb==null||!kb[bindings[DayKey].Value].wasPressedThisFrame||SystemModifier(kb)||
                kb.ctrlKey.isPressed||kb.shiftKey.isPressed)return;
            ShortcutDay();
        }catch(Exception e){KeyFailure(e);}
    }
    // NextDay ships with a gamepad hold only. An optional keyboard press
    // uses the live clock button, including its existing turn review.
    void ShortcutDay(){
        var g=G.Inst;
        if(!g||g.Pointer!=keysOwner||!ClockReady(g)||Common.Player==null||TurnBlocked(g)||
           Time.unscaledTime<ignoreClockUntil||dragPointer!=int.MinValue||
           g.HasRitePanelShow()||g.HasCardInfoShow()||(g.GlobalMask&&g.GlobalMask.activeInHierarchy)||
           (g.OperationMask&&g.OperationMask.activeInHierarchy)||(g.currentWizardController&&g.currentWizardController.isActiveAndEnabled)||
           (g.escGameController&&g.escGameController.isActiveAndEnabled)||(g.promptChangeNameController&&g.promptChangeNameController.isActiveAndEnabled)||
           (g.noteListController&&g.noteListController.isActiveAndEnabled)||(g.slideController&&g.slideController.isActiveAndEnabled))return;
        var maskParent=g.NextRoundMask?g.NextRoundMask.transform.parent:null;
        var cached=maskParent?maskParent.Find("Next Round Mask For Cached Event"):null;
        if(cached&&cached.gameObject.activeInHierarchy)return;
        var selected=EventSystem.current?EventSystem.current.currentSelectedGameObject:null;
        if(selected&&(selected.GetComponent<TMP_InputField>()||selected.GetComponent<InputField>()))return;
        clockButton.onClick.Invoke();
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
    // Court has a separate allowlist. The normal audience, the sultan's rest,
    // character stories and petitions all use 5001001, sometimes on the same page.
    const string CourtCharm="6f9adb3b-44cc-4006-bc58-977a4f77078c";
    const string CourtFirstRestAward="129115b2-3d05-44c3-8929-8ec1978f0703";
    const string CourtRestAward="58994dd5-122d-4a71-a2b7-1ad2b42dd1a3";
    static readonly HashSet<string> courtRoutine=new(StringComparer.Ordinal){
        "324efbac-0f66-4d0a-b514-57eb753c1efd", // ordinary slander +1
        "0a261df5-f3c0-4927-8125-b3bfb4c6ef9b", // tie
        "08bcd501-146a-4fd4-a548-b73e82e9c2ff", // support wins
        // End of the audience only. The subsequent rite 5001004 stays manual.
        CourtFirstRestAward, CourtRestAward, // rest, authority +1
        "70028e05-8173-4cb6-ad2e-42f950cb250a", // rest, no change
        "a08f81a8-fb9b-44c8-8ee2-d0df681fa7f2", // fatigue, next audience
        "e5767ee5-8a2f-4c26-9769-640b140acca1",
        "8076f419-3d94-4335-af64-9c3653591159", // ordinary intelligence, early/late
        "5a1de5e4-6ac8-443d-8e66-7e19f3db94f7",
        "fd8d5acb-c4e4-4ee3-a05b-0c3546f24675", // Lady Becky +1 gold, early/late
        "8cec031b-3f16-4d70-bc32-84f00a8673e8",
        "d15490e3-8fe4-4109-bb79-4cf64f025128", // her recurring appearance
        "c3662b28-907b-4004-bacc-ca2129e20e2e", // no delegate
        "01ad0d70-dab9-498f-966f-4bd62e41eeed", // Zina's inspiration
        CourtCharm, // recurring support from a delegate wearing the charm
        "a7023cbc-94ee-4b02-ba2b-cd0f6f8a83be", // routine progress only, never event 5300601
    };
    // The seven coin/intelligence jobs each have one roll and four outcomes.
    // Match the rite as well as the receipt. Some tiers share the same text
    // despite having different rewards, so leave the game's own result intact.
    static readonly Dictionary<int,string[]> jobReceipts=new(){
        [5003020]=new[]{ // 宫廷事务
            "abc15ceb-f120-4e90-a337-f5788cb10e3f","74d1804a-90a8-47e5-9bb6-9ee925ae4df5",
            "df3deb89-7c95-4d6b-8e9b-a5b6a346241b","2060e204-8522-44c9-9a1d-3a78444bc701"},
        [5003021]=new[]{ // 皇家图书馆
            "4a2b476f-3e50-4f6d-b10b-bbb5a720efe5","6e7bbe24-37f2-4141-9a6b-a8aec6b6df15",
            "f447319b-c224-42f3-b54f-0630ea3c9243","06fb0be9-6136-4fcc-a84f-0ccbcdc586d9"},
        [5003022]=new[]{ // 出卖苦力
            "10b9901f-5abe-4f85-9786-cd6e8cf12e1c","4bbdb133-0215-4edf-aa94-f0604da9dccd",
            "5728c1ca-dcf2-479a-8a78-45f5d925b488","39ce091c-fbc9-414b-aac7-fc43a7fac8fe"},
        [5003023]=new[]{ // 在宴会上演出
            "dcc01e20-c342-4f36-8249-4d0a01ebf943","afc3f192-4c18-48bb-be63-2c5219ba3668",
            "7542f716-2256-4624-8061-fa8fa21abac0","3ff3b6bf-4686-45ed-8570-67a2b0e9beb1"},
        [5003024]=new[]{ // 黑吃黑
            "ce5b8710-faae-43eb-a0b0-c669ddaa6a84","73a76f5c-78e7-40e0-b7ff-3f486023ce50",
            "8ce0b0de-8dbe-4504-be8d-08114aec5891","621bd141-bca4-4635-9dbf-5cb3475e9084"},
        [5003025]=new[]{ // 酒馆拳斗
            "18c32edb-c2c0-44f6-b896-492143b47770","ba144b83-0b43-4750-ab01-b041df35faed",
            "f6a90916-0950-4440-afc1-a8d3c84c77f4","a8aa436c-b376-4b11-a311-6d8287470d22"},
        [5003026]=new[]{ // 狩猎游戏
            "67a58725-8767-4710-89af-07292b7f32f7","38f6eacb-c8dc-4047-881a-523f2a8c3add",
            "fb5cb6aa-7a5a-48c4-b213-9ba88299020f","305a43ba-6c29-4407-92a2-ad74d9389a82"},
    };
    static bool FastEnabled(int id)=>id switch {
        5001001=>Steward.fastCourt.Value,
        5000131 or 5000137=>Steward.fastFacilities.Value,
        5000001=>Steward.fastHome.Value,5001501=>Steward.fastBath.Value,
        5000161 or 5002006 or 5002036 or 5002037 or 5002038=>Steward.fastBooks.Value,
        _=>jobReceipts.ContainsKey(id)&&Steward.fastJobs.Value
    };
    float nextResultPoll;
    IntPtr resultRite,lastAdvance;
    float textRetryAt;
    string textRetryPage;
    bool resultPaused,loggedResultError;
    int resultSteps,knownParts;
    bool trackingCourt,carriedDice;
    int courtTyped,courtAnimations,courtBubbles;
    string lastDisplay,poetLine,fixedOpening,charmTitle,charmText,courtHold;
    const string PoetInspiration="6625cba2-14d7-4cad-a2eb-da6d62dc16b5";
    readonly Dictionary<string,string> shortLines=new();
    readonly List<string> specialLines=new();
    readonly HashSet<string> fixedLines=new(StringComparer.Ordinal);
    // Only the active result tray owns these transient views. Leave the scene
    // clock, the player's AUTO setting and the shared promise timer untouched.
    const float CourtRate=3f,CourtBubbleSeconds=.18f;
    readonly List<(UnityEngine.AnimationState clip,float speed)> courtClips=new();
    readonly HashSet<IntPtr> courtEffects=new();
    readonly Dictionary<IntPtr,gameplay::OpCardNewController> courtViews=new();
    bool courtMotionError;
    [HideFromIl2Cpp]
    void RestoreCourtSpeed(){
        foreach(var (clip,speed) in courtClips){
            try{if(clip&&clip.speed==CourtRate)clip.speed=speed;}
            catch(Exception){ /* A destroyed scene can already have released its clips. */ }
        }
        courtClips.Clear();courtEffects.Clear();courtViews.Clear();
    }
    [HideFromIl2Cpp]
    void SpeedCourtCards(gameplay::RiteResultPanelController panel){
        try{
            var tray=panel.opCards;
            if(!tray||!tray.gameObject.activeInHierarchy)return;
            for(int i=0,n=tray.childCount;i<n;i++){
                var child=tray.GetChild(i);
                if(!child||!child.gameObject.activeInHierarchy)continue;
                if(!courtViews.TryGetValue(child.Pointer,out var op)||!op){
                    op=child.GetComponent(Il2CppType.Of<gameplay::OpCardNewController>())?.TryCast<gameplay::OpCardNewController>();
                    if(!op)continue;
                    courtViews[child.Pointer]=op;
                }
                if(!op.isActiveAndEnabled||op.rebirth_sudan)continue;
                var ticket=op.promise;
                if(ticket==null||ticket.Pointer==panel.finalPromise.Pointer||ticket.CurState!=RSG.PromiseState.Pending||
                   courtEffects.Contains(ticket.Pointer))continue;
                if(op.PopStartTime>0){
                    // The bubble has its own request. Let Update hide it and
                    // run the original callback once, after a short display.
                    float clock=Time.time;
                    if(!op.Pop||!op.Pop.activeInHierarchy||clock-op.PopStartTime<CourtBubbleSeconds)continue;
                    float lifetime=GameApplication.datapool?.config?.variable?.pop_show_time??5f;
                    if(float.IsNaN(lifetime)||float.IsInfinity(lifetime))continue;
                    float expired=clock-Math.Max(5f,lifetime)-.1f;
                    if(expired<=0||expired>=op.PopStartTime)continue;
                    op.PopStartTime=expired;
                    courtEffects.Add(ticket.Pointer);courtBubbles++;
                    continue;
                }
                // Preserve the animation's Done event, including card handoff.
                // Never resolve it or force a timeout from the mod.
                var anim=op.Animation;
                if(!anim||!anim.isPlaying)continue;
                for(int k=0,count=anim.GetStateCount();k<count;k++){
                    var clip=anim.GetStateAtIndex(k);
                    if(!clip||!clip.enabled||clip.name is not ("add_tag" or "remove_tag" or "equip" or "equip_sfx" or
                        "unequip" or "unequip_recovery" or "unequip_sfx" or "new"))continue;
                    float speed=clip.speed;
                    if(!(speed>0&&speed<CourtRate))continue;
                    courtClips.Add((clip,speed));
                    clip.speed=CourtRate;
                    courtEffects.Add(ticket.Pointer);courtAnimations++;
                }
            }
        }catch(Exception ex){
            RestoreCourtSpeed();courtMotionError=true;
            Steward.Self.Log.LogWarning("Court card speed unavailable, continuing text: "+ex.Message);
        }
    }
    [HideFromIl2Cpp]
    void ResetResult(IntPtr key){
        if(trackingCourt)
            Steward.Self.Log.LogInfo($"Court fast typed={courtTyped} waits={resultSteps} priorDice={carriedDice} manual={resultPaused} hold={courtHold??"-"} animations={courtAnimations} bubbles={courtBubbles}");
        RestoreCourtSpeed();
        trackingCourt=carriedDice=false;courtTyped=courtAnimations=courtBubbles=0;
        charmTitle=charmText=courtHold=null;
        resultRite=key;lastAdvance=IntPtr.Zero;resultPaused=false;resultSteps=knownParts=0;
        textRetryPage=null;textRetryAt=0;
        lastDisplay=poetLine=fixedOpening=null;shortLines.Clear();specialLines.Clear();fixedLines.Clear();
    }
    [HideFromIl2Cpp]
    static string PlainResult(string text)=>Regex.Replace(text??"",@"<[^>]*>|\s+|[\u200B\uFEFF]","");
    // Hassan's recurring +1 inspiration is defined on his card, not on the rite.
    // Index it only for a participant in this fast result. Do not whitelist his
    // poetry, feasts, other card effects or any otherwise-manual event.
    [HideFromIl2Cpp]
    void IndexPoet(Rite rite){
        if(rite.id is 5000131 or 5000137)return;
        var cards=rite.cards;
        for(int i=0,n=cards?.Count??0;i<n;i++){
            var c=cards[i];if(c==null||c.id!=2000460)continue;
            var extra=c.data?.post_rite;
            for(int j=0;j<(extra?.Length??0);j++){
                var part=extra[j];
                if(part==null||part.guid!=PoetInspiration||!string.IsNullOrWhiteSpace(part.result_title))continue;
                string line=PlainResult(part.result_text);
                if(line.Length==0)return;
                poetLine=line;
                if(rite.id==5001001)fixedLines.Add(line);
                return;
            }
        }
    }
    [HideFromIl2Cpp]
    bool PoetReceipt(string guid,string title,string text)=>poetLine!=null&&guid==PoetInspiration&&
        string.IsNullOrWhiteSpace(title)&&PlainResult(text)==poetLine;
    [HideFromIl2Cpp]
    bool FixedReceipt(int id,string guid,string title,string text)=>id switch{
        5001001 when guid==CourtCharm=>charmTitle!=null&&title==charmTitle&&text==charmText,
        5001001=>courtRoutine.Contains(guid)&&string.IsNullOrWhiteSpace(title),
        5000131=>guid=="2414336a-6b37-4564-97a2-49775cb40d3d",
        5000137=>guid=="c40c8761-1a53-4fb5-808f-1217b79835b0",
        _=>false
    };
    [HideFromIl2Cpp]
    void IndexFixedText(RiteNode data,int id){
        var other=new HashSet<string>(StringComparer.Ordinal);
        foreach(var group in new[]{data.settlement_prior,data.settlement,data.settlement_extre}){
            if(group==null)continue;
            for(int i=0;i<group.Length;i++){
                var part=group[i];if(part==null)continue;
                string line=PlainResult(part.result_text);
                if(line.Length==0)continue;
                string title=PlainResult(part.result_title);
                // This fixed equipment notice has a separate heading. Accept only
                // its own localized title and body, even if the queue arrives first.
                if(id==5001001&&part.guid==CourtCharm&&title.Length>0){
                    charmTitle=part.result_title;charmText=part.result_text;
                }
                var lines=FixedReceipt(id,part.guid,part.result_title,part.result_text)?fixedLines:other;
                if(id==5001001&&title.Length>0)lines.Add(title);
                lines.Add(line);
                // The game appends the counter change before it queues the rest
                // receipt. It stays in the buffer through intelligence and inspiration.
                // Never accept a bare counter change or attach one to another result.
                if(id==5001001&&lines==fixedLines&&part.guid is (CourtFirstRestAward or CourtRestAward))
                    lines.Add(line+"权势+1");
                // A result can pause at a paragraph boundary, e.g. ordinary slander.
                // Keep collisions with any manual paragraph out of the allowlist.
                if(part.result_text.Contains('\n')){
                    var first=PlainResult(part.result_text.Split('\n')[0]);
                    if(first.Length>0)lines.Add(first);
                }
                if(id!=5001001&&title.Length>0)lines.Add(title+line);
            }
        }
        // A translation or another mod can give a special and a routine part identical text.
        fixedLines.ExceptWith(other);
        // Settlement writes the rite's description first, then appends each
        // receipt to the same buffer. The description is valid only at its start.
        string opening=PlainResult(data.text);
        if(opening.Length!=0&&!other.Contains(opening))fixedOpening=opening;
    }
    [HideFromIl2Cpp]
    bool FixedTextReady(gameplay::RiteResultPanelController panel,string text){
        // Neither ordinary audience lines nor weekly receipts need a roll.
        var intro=panel.riteResultDicePromptController;
        var count=panel.riteResultDiceCountPromptController;
        // Settlement resets showWaiting but only the next ShowWaiting(type)
        // overwrites waitingDice. A finished roll can leave that bit set while
        // the next introduction types. Never latch that transition as a story.
        if((intro&&intro.IsShowing)||(count&&count.IsShowing))return false;
        if(panel.waitingDice){
            if(panel.showWaiting){if(trackingCourt)courtHold="dice";resultPaused=true;return false;}
            if(trackingCourt)carriedDice=true;
        }
        // A queue can be drained and refilled without changing its length.
        var parts=panel.settlements;
        for(int i=0,n=parts?.Count??0;i<n;i++){
            var part=parts[i];
            var guid=part?.guid;
            if(part==null||(!FixedReceipt(panel.rite.id,guid,part.result_title,guid==CourtCharm?part.result_text:null)&&
                !(guid==PoetInspiration&&PoetReceipt(guid,part.result_title,part.result_text)))){
                if(trackingCourt)courtHold=$"manual[{i}/{n}]={guid??"unknown"}";
                resultPaused=true;return false;
            }
        }
        if(text==null||fixedLines.Count==0)return false;
        // The initial prompt can show the description alone, or only its icon.
        bool waiting=panel.showWaiting&&panel.waitingPromise!=null;
        string displayed=text;
        if(waiting){
            var hint=panel.RITE_SETTLEMENT_RESULT_NORMAL_WAITING;
            if(string.IsNullOrEmpty(hint)||!text.EndsWith(hint,StringComparison.Ordinal))
                hint=panel.RITE_SETTLEMENT_RESULT_NORMAL_WAITING_Gamepad;
            if(!string.IsNullOrEmpty(hint)&&text.EndsWith(hint,StringComparison.Ordinal))
                text=text.Substring(0,text.Length-hint.Length);
        }
        if(displayed==lastDisplay)return true;
        var body=PlainResult(text);
        if(body.Length==0)
            return waiting&&resultSteps==0&&(parts?.Count??0)==0&&panel.textResultShowPromise==null&&
                panel.resultBuff?.Length==0&&panel.dicePromptBuff?.Length==0;
        int start=fixedOpening!=null&&body.StartsWith(fixedOpening,StringComparison.Ordinal)?fixedOpening.Length:0;
        if(start==body.Length){
            // Never accept a stale opening in front of an unrendered story.
            if(panel.resultBuff?.Length>0&&PlainResult(panel.resultBuff.ToString())!=body)return false;
            return resultSteps==0||(waiting&&panel.waitingPromise.Pointer==lastAdvance);
        }
        // The game can append a story before its GUID appears. Require every
        // visible paragraph to match, even after a recognized receipt.
        for(int pos=start;pos<body.Length;){
            int match=0;
            foreach(string line in fixedLines)
                if(line.Length>match&&line.Length<=body.Length-pos&&
                   string.CompareOrdinal(body,pos,line,0,line.Length)==0)match=line.Length;
            if(match==0){
                if(trackingCourt)courtHold=$"text@{pos}/{body.Length},parts={parts?.Count??0},wait={waiting}";
                return false;
            }
            pos+=match;
        }
        if(trackingCourt)courtHold=null;
        lastDisplay=displayed;
        return true;
    }
    // Let the game show the full notice and generate the follow-up on the map.
    // The lease, personal stories and event 5300601 have separate manual steps.
    static bool DailyNotice(int id,string guid,string title){
        if(id==5000001&&guid=="013bb3a7-d3e5-43c0-a8df-03247e2842a0")
            return title=="你尝试将空房挂牌出租";
        if(!string.IsNullOrWhiteSpace(title))return false;
        return id switch {
            5000001=>guid is "6f3fa8e3-f90d-49d5-b405-e81a4edff1a3" or "deec9d64-bc7c-4e4c-8308-ae384bf0c3a0",
            5001501=>guid is "961b375d-f053-4ffa-b8eb-d95f698e1bd6" or "921bd4e3-23c7-4f44-a590-6afc73b0e984",
            5002006=>guid=="ecb8c76f-d664-4ab9-ac35-a0f961e2cf6e",
            _=>false
        };
    }
    [HideFromIl2Cpp]
    void IndexResultText(RiteNode data,int id){
        if(jobReceipts.TryGetValue(id,out var expected)){
            // The dice prompt comes before any receipt is queued. Check the
            // definition now so an added story branch stays manual from the start.
            var outcomes=data?.settlement;
            if(outcomes?.Length!=expected.Length||data.settlement_prior?.Length>0||data.settlement_extre?.Length>0){
                resultPaused=true;return;
            }
            for(int i=0;i<expected.Length;i++){
                var part=outcomes[i];
                if(part==null||part.guid!=expected[i]||!string.IsNullOrWhiteSpace(part.result_title)){
                    resultPaused=true;return;
                }
            }
            return;
        }
        // Some lines are rendered before their Settlement is enqueued.
        // Leave choices, modded lines and story branches at the game's normal speed.
        if(data==null)return;
        if(id is 5001001 or 5000131 or 5000137){IndexFixedText(data,id);return;}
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
                if(DailyNotice(id,part.guid,part.result_title))continue;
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
        jobReceipts.TryGetValue(panel.rite.id,out var job);
        // The queue can replace a receipt with a story between two polls.
        for(int i=0;i<n;i++){
            var part=parts[i];
            if(part==null||string.IsNullOrEmpty(part.guid))return false;
            if(job!=null){
                if(job.Contains(part.guid)&&string.IsNullOrWhiteSpace(part.result_title))continue;
                if(PoetReceipt(part.guid,part.result_title,part.result_text))continue;
                return false;
            }
            if(!routine.TryGetValue(part.guid,out var brief)){
                if(DailyNotice(panel.rite.id,part.guid,part.result_title))continue;
                if(PoetReceipt(part.guid,part.result_title,part.result_text))continue;
                return false;
            }
            if(i<knownParts)continue;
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
        bool keepSpeed=false;
        try{
            if(failed||!root)return;
            var g=G.Inst;
            // Spot the first audience frame even when the previous panel just
            // scheduled an idle poll. Do not busy-loop or drain multiple
            // promises in a frame: native callbacks may open a choice.
            if(now<nextResultPoll&&(trackingCourt||!g||!g.riteSettling||!Steward.fastCourt.Value||
               !g.riteResultPanel||g.riteResultPanel.rite?.id!=5001001))return;
            nextResultPoll=now+.12f;
            var panel=g&&g.isActiveAndEnabled&&!g.GameOver?g.riteResultPanel:null;
            if(!panel||!panel.isActiveAndEnabled||panel.noShow||panel.rite==null||
               !FastEnabled(panel.rite.id)||panel.finalPromise==null){
                if(resultRite!=IntPtr.Zero)ResetResult(IntPtr.Zero);
                return;
            }
            if(resultRite!=panel.rite.Pointer){
                ResetResult(panel.rite.Pointer);
                trackingCourt=panel.rite.id==5001001;
                if(panel.rite.data!=null)IndexPoet(panel.rite);
                IndexResultText(panel.rite.data,panel.rite.id);
            }
            if(trackingCourt&&(panel.finalPromise.CurState!=RSG.PromiseState.Pending||
               (panel.nextAction!=null&&panel.btnNext&&panel.btnNext.isActiveAndEnabled&&panel.btnNext.interactable&&
                !panel.showWaiting&&panel.textResultShowPromise==null)))return;
            if(resultPaused||running||homePending||modal.activeSelf||menu.activeSelf||options.activeSelf||
               roster.activeSelf||g.CurrentDrag!=null||g.HasBagPanelShow()||
               (g.confirmController&&g.confirmController.gameObject.activeInHierarchy)||
               (g.optionController&&g.optionController.gameObject.activeInHierarchy)||
               (g.storyController&&g.storyController.gameObject.activeInHierarchy)||
               (g.promptController&&g.promptController.gameObject.activeInHierarchy))return;
            var view=panel.textResult;
            if(trackingCourt)nextResultPoll=now;
            if(panel.rite.id is 5001001 or 5000131 or 5000137){
                if(!FixedTextReady(panel,view&&view.isActiveAndEnabled?view.Text:null))return;
            }else if(!Ordinary(panel)){resultPaused=true;return;}
            if(trackingCourt){
                if(!courtMotionError&&lastDisplay!=null&&panel.settlements?.Count>0){
                    SpeedCourtCards(panel);
                    keepSpeed=!courtMotionError;
                }
            }else nextResultPoll=now+.035f;
            if(panel.rite.id==5000161&&!LibraryReady(view&&view.isActiveAndEnabled?view.Text:null))return;
            var count=panel.riteResultDiceCountPromptController;
            var intro=panel.riteResultDicePromptController;
            bool rolled=count&&count.IsShowing;
            bool job=jobReceipts.ContainsKey(panel.rite.id);
            if(job&&panel.finalPromise.CurState!=RSG.PromiseState.Pending)return;
            if(rolled){
                if(count.GoldAddCount>0||count.RedrawUsed||
                   (job&&((count.GoldConfirmButton&&count.GoldConfirmButton.isActiveAndEnabled&&count.GoldConfirmButton.interactable)||
                          (count.RedrawConfirmButton&&count.RedrawConfirmButton.isActiveAndEnabled&&count.RedrawConfirmButton.interactable)))){
                    resultPaused=true;return;
                }
                if(count.BlockAction)return;
            }
            // While the dice are on screen the hidden text label can still
            // report TypeDone=false. Follow the active dice request in that case.
            bool jobDice=job&&(rolled||(intro&&intro.IsShowing));
            if(jobDice&&view&&view.isActiveAndEnabled&&!view.TypeDone&&
               panel.textResultShowPromise?.CurState==RSG.PromiseState.Pending){
                // DoNext can finish a pending paragraph instead of rolling.
                // Finish only the label now, then recheck the dice on the next poll.
                if(panel.textResultShowPromise.Pointer!=panel.finalPromise.Pointer)view.ForceTypeDone();
                return;
            }
            if(view&&view.isActiveAndEnabled&&!jobDice){
                if(!view.TypeDone){
                    var typing=panel.textResultShowPromise;
                    bool bodyClick=panel.rite.id==5001001||job;
                    if(typing!=null&&(!bodyClick||typing.CurState==RSG.PromiseState.Pending)){
                        // A body click finishes this typewriter AND completes its
                        // pending text request. The next wait is checked afresh.
                        if(bodyClick){
                            if(typing.Pointer!=panel.finalPromise.Pointer&&panel.rite.Pointer==resultRite){
                                if(trackingCourt)courtTyped++;
                                panel.DoNext();
                            }
                        }else view.ForceTypeDone();
                        return;
                    }
                    // UpdateWaiting redraws the click hint and can reset TypeDone
                    // with no typing promise. A real text wait still takes priority.
                    if(!panel.showWaiting||panel.waitingPromise==null||panel.waitingDice)return;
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
            // The same prompt may remain visible for several frames during a fade.
            // Advance only once per pending request. Never advance the final result.
            var prompt=rolled?count.ShowPromise:intro&&intro.IsShowing?intro.ShowPromise:
                panel.showWaiting?panel.waitingPromise:null;
            if(prompt==null||panel.rite?.Pointer!=resultRite)return;
            // The normal wait can appear one frame before DoNext accepts it.
            // Allow one retry on an unchanged pending paragraph. Dice, new
            // stories, empty pages and the final check are never retry targets.
            bool audience=panel.rite.id==5001001;
            if((audience||job)&&(prompt.CurState!=RSG.PromiseState.Pending||panel.finalPromise.Pointer==prompt.Pointer))return;
            if(prompt.Pointer==lastAdvance){
                if(textRetryPage==null||now<textRetryAt||!panel.showWaiting||jobDice||!view||!view.isActiveAndEnabled||
                   panel.waitingDice||panel.waitingPromise?.Pointer!=prompt.Pointer||
                   panel.finalPromise.Pointer==prompt.Pointer||view.Text!=textRetryPage)return;
                textRetryPage=null;
                if(!audience)nextResultPoll=now+.09f;
                panel.DoNext();
                return;
            }
            if(++resultSteps>48){resultPaused=true;return;}
            lastAdvance=prompt.Pointer;
            bool paragraph=panel.showWaiting&&!jobDice&&!panel.waitingDice&&view&&view.isActiveAndEnabled;
            textRetryPage=paragraph&&((job&&!string.IsNullOrWhiteSpace(view.Text))||
                (audience&&(view.Text==lastDisplay||(fixedOpening!=null&&PlainResult(view.Text)==fixedOpening))))?view.Text:null;
            textRetryAt=now+(audience?.075f:.45f);
            if(!audience)nextResultPoll=now+.09f;
            panel.DoNext();
        }catch(Exception ex){
            resultPaused=true;
            if(!loggedResultError){loggedResultError=true;Steward.Self.Log.LogWarning("Manual settlement fallback: "+ex);}
        }finally{
            if((!keepSpeed||resultPaused)&&(courtClips.Count!=0||courtViews.Count!=0))RestoreCourtSpeed();
        }
    }
}
// Sweep only known rites. Position is one-based, matching the config keys s1, s2, ...
public partial class Board {
    static readonly int[] defaults={
        5001001,5000133,5002036,5002037,5002038,5000001,5002006,
        5001501,5000135,5000140,5000789,5004001,5003025,5008123,
        5000136,5000134,5000132,5000060,5006009,5006685,5006677,
        5003020,5003022,5003024,5003026,5003021,5003023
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
    const int OrderRows=7;
    int OrderPages=>(priority.Count+OrderRows-1)/OrderRows;
    readonly GameObject[] orderRows=new GameObject[OrderRows];
    readonly Text[] labels=new Text[OrderRows], switches=new Text[OrderRows];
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
                // Older lists omit newly supported jobs. Restore the saved order
                // and both signs, then append missing jobs with their defaults.
                var ids=data.Select(Math.Abs).ToArray();
                if(ids.Distinct().Count()==ids.Length&&ids.All(id=>defaults.Contains(id))){
                    priority.Clear();priority.AddRange(ids);priority.AddRange(defaults.Except(ids));
                    foreach(int x in data){if(x<0)off.Add(-x);else off.Remove(x);}
                }
            }
        }catch(Exception ex){Steward.Self.Log.LogWarning(ex.Message);}
        sweepBar=Node(box.transform,"Sweep",12,0,ContentWidth,42);
        sweepText=LedgerButton(Node(sweepBar.transform,"Start",0,0,120,42),"一键清扫",StartSweep,true,18);
        var unload=Node(sweepBar.transform,"Unequip",128,0,112,42);
        unloadText=LedgerButton(unload,"一键卸装",UnloadGear,false,17);
        unloadButton=unload.GetComponent<Button>();
        AppDomain.CurrentDomain.SetData("local.sultan.daily.toggleUnequipLock",new Action<Card>(ToggleUnequipLock));
        options=Node(root.transform,"SweepSettings",0,0,0,0);
        var rt=options.GetComponent<RectTransform>();rt.anchorMin=Vector2.zero;rt.anchorMax=Vector2.one;rt.offsetMin=rt.offsetMax=Vector2.zero;
        options.AddComponent<Image>().color=new Color(0,0,0,.65f);
        var panel=Node(options.transform,"Priority",-325,-325,650,650,.5f,.5f);
        settingsTitle=PageHeading(panel,650,"清扫顺序");
        visitPolicy=SettingRow(Node(panel.transform,"VisitPayment",24,56,602,44),"书店和浴场无卡或关闭用卡时",()=>{
            ToggleVisitGold();DrawOrder();
        });
        for(int i=0;i<OrderRows;i++){
            int row=i;
            orderRows[i]=Node(panel.transform,"Job"+i,0,112+i*58,650,46);
            var line=orderRows[i].transform;
            labels[i]=Label(Node(line,"Name",32,0,302,46),"",19,ivory,Anchor.MidlineLeft);
            labels[i].enableWordWrapping=false;labels[i].enableAutoSizing=true;
            labels[i].fontSizeMin=14;labels[i].fontSizeMax=19;hudLabels.Add(labels[i]);
            switches[i]=LedgerButton(Node(line,"Enabled",344,0,108,46),"",()=>EditOrder(row,0),true,17);
            LedgerButton(Node(line,"Up",462,0,77,46),"上移",()=>EditOrder(row,-1),false);
            LedgerButton(Node(line,"Down",549,0,77,46),"下移",()=>EditOrder(row,1),false);
        }
        Trim(panel,24,519,602,1,brass);Trim(panel,325,519,5,5,gold,0,1,true);
        Label(Node(panel.transform,"Note",18,525,614,50),"关闭后不清扫、不提醒。打开事件点「加入提醒」可仅提醒。\n鳄鱼池需先手动放入罪证。",16,muted,Anchor.Center);
        LedgerButton(Node(panel.transform,"Prev",24,582,145,45),"上一页",()=>{settingsPage=(settingsPage+OrderPages-1)%OrderPages;DrawOrder();},false);
        LedgerButton(Node(panel.transform,"Next",179,582,145,45),"下一页",()=>{settingsPage=(settingsPage+1)%OrderPages;DrawOrder();},false);
        LedgerButton(Node(panel.transform,"Back",334,582,141,45),"返回",BackFromSettings,false);
        LedgerButton(Node(panel.transform,"Done",485,582,141,45),"完成",()=>options.SetActive(false),true);
        options.SetActive(false);
    }
    [HideFromIl2Cpp]
    void DrawOrder(){
        settingsTitle.text="清扫顺序     "+(settingsPage+1)+" / "+OrderPages;
        visitPolicy.text=allowVisitGold?"付 1 金":"跳过";
        SetChoice(visitPolicy,allowVisitGold);
        for(int i=0;i<OrderRows;i++){
            int k=settingsPage*OrderRows+i;
            orderRows[i].SetActive(k<priority.Count);
            if(k>=priority.Count)continue;
            int id=priority[k];
            labels[i].text=(k+1)+"   "+names[id]+(PassId(id)!=0?"   "+(UsePass(id)?PassName(id):allowVisitGold?"1 金":"用卡关闭，跳过"):
                prices.TryGetValue(id,out var pay)?"   "+pay.amount+" 金":
                id is 5003024 or 5003025?"   可能受伤":"");
            bool enabled=SweepEnabled(id);
            switches[i].text=enabled?"已开启":reminderOnly.Contains(id)?"仅提醒":"已关闭";
            labels[i].color=enabled?ivory:muted;
            SetChoice(switches[i],enabled);
        }
    }
    [HideFromIl2Cpp]
    void EditOrder(int row,int direction){
        int i=settingsPage*OrderRows+row,j=i+direction;
        if(row<0||row>=OrderRows||i<0||i>=priority.Count||j<0||j>=priority.Count)return;
        int id=priority[i];
        if(direction==0){
            bool close=Tracked(id);
            SetPin(id,null);
            if(close)off.Add(id);else off.Remove(id);
            page=0;refresh=0;
        }else{
            priority[i]=priority[j];priority[j]=id;settingsPage=j/OrderRows;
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
    static bool Eligible(Rite r)=>r!=null&&r.is_show&&!r.IsCleaned&&r.data!=null&&!r.start&&HouseClosedDays(Common.Player,r.id)==0;
    Text unloadText;
    Button unloadButton;
    float unloadUntil,unloadCooldown;
    // A lock follows one person, not a particular sword or all copies of an NPC.
    // Keep it separate from the list of people excluded from assignment.
    static readonly Dictionary<(int config,int uid),int> unloadLocks=new();
    [HideFromIl2Cpp]
    internal static void LoadUnequipLocks(string saved){
        unloadLocks.Clear();
        foreach(string row in (saved??"").Split(',')){
            var parts=row.Split('/');
            if(parts.Length==3&&int.TryParse(parts[0],out int config)&&
               int.TryParse(parts[1],out int uid)&&uid>0&&int.TryParse(parts[2],out int kind)&&kind>=0)
                unloadLocks[(config,uid)]=kind;
        }
    }
    [HideFromIl2Cpp]
    internal static bool UnequipLocked(Player p,Card c)=>unloadLocks.Count!=0&&p!=null&&c!=null&&
        unloadLocks.TryGetValue((p.configId,c.uid),out int kind)&&kind==PersonKey(c);
    [HideFromIl2Cpp]
    void ToggleUnequipLock(Card person){
        var g=G.Inst;var p=Common.Player;
        if(!g||!g.isActiveAndEnabled||g.GameOver||p==null||person==null||person.uid<=0||
           running||homePending||InSettings()||modal.activeSelf||g.riteSettling||g.CurrentDrag!=null||
           (g.NextRoundMask&&g.NextRoundMask.activeInHierarchy)||
           (g.riteResultPanel&&g.riteResultPanel.isActiveAndEnabled)||
           !CardExtensions.IsChar(person)||!CardExtensions.IsHandCard(person)||!InCards(p,person))return;
        SaveEquipmentLock(p,person);
    }
    [HideFromIl2Cpp]
    bool SaveEquipmentLock(Player p,Card person){
        var key=(p.configId,person.uid);
        bool protect=!UnequipLocked(p,person);
        string before=Steward.unequipLocks.Value;
        if(protect)unloadLocks[key]=PersonKey(person);
        else unloadLocks.Remove(key);
        unloadUntil=Time.unscaledTime+1.7f;
        try{
            Steward.unequipLocks.Value=string.Join(",",unloadLocks.OrderBy(x=>x.Key.config).ThenBy(x=>x.Key.uid)
                .Select(x=>x.Key.config+"/"+x.Key.uid+"/"+x.Value));
        }catch(Exception ex){
            LoadUnequipLocks(before);
            unloadText.text="锁定保存失败";
            Steward.Self.Log.LogError(ex);
            return false;
        }
        unloadText.text=protect?"已锁定装备":"已解除锁定";
        Steward.Self.Log.LogInfo($"Unequip lock uid={person.uid} locked={protect}");
        return true;
    }
    GameObject dress;
    Text dressText;
    float dressUntil;
    IntPtr dressRite;
    // Auto-seated allies cannot leave their slot. Only consider them before
    // confirmation, when that exact card contributes to an explicit dice roll.
    [HideFromIl2Cpp]
    static bool FixedDressRole(Rite rite,int index,Card person){
        if(rite==null||rite.start||rite.IsCleaned||index<0||person==null)return false;
        int author=InspirationRole(rite.id).author;
        if(author!=0&&(index!=0||person.id!=author))return false;
        var cards=rite.cards;
        return cards!=null&&index<cards.Count&&cards[index]?.Pointer==person.Pointer&&
            RoleStats(rite.id).ContainsKey(index+1);
    }
    [HideFromIl2Cpp]
    static bool CanDressHere(Rite rite,S seat,Card person){
        if(rite==null||rite.start||rite.IsCleaned||!seat||!seat.gameObject.activeInHierarchy||
           person==null||seat.Current?.Pointer!=person.Pointer||!CardExtensions.IsChar(person)||
           !CardExtensions.IsHandCard(person))return false;
        var slot=seat.Slot;
        if(slot==null||slot.is_enemy)return false;
        return slot.open_adsorb?FixedDressRole(rite,seat.Index,person):seat.CanMove(person);
    }
    [HideFromIl2Cpp]
    static List<(S seat,Card owner)> DressTargets(Player p,P panel,out int locked){
        locked=0;
        var result=new List<(S seat,Card owner)>();
        var seen=new HashSet<int>();
        var rite=panel.Current;
        var slots=panel.Slots;
        for(int i=0;slots!=null&&i<slots.Count;i++){
            var seat=slots[i];
            var person=seat?seat.Current:null;
            if(!CanDressHere(rite,seat,person)||!seen.Add(person.uid))continue;
            if(UnequipLocked(p,person)){locked++;continue;}
            result.Add((seat,person));
        }
        return result.OrderBy(x=>x.seat.Index).ToList();
    }
    [HideFromIl2Cpp]
    void DrawDress(P panel,float now){
        if(panel.Current.start){dressText.text="全队穿装 · 任务已开始";return;}
        if(SkipJewelryDress(panel))return;
        if(now<dressUntil&&dressRite==panel.Current.Pointer)return;
        var targets=DressTargets(Common.Player,panel,out int locked);
        int people=targets.Count;
        if(panel.Current.id==5000100){
            if(people==0){dressText.text=locked>0?"热娜已锁定 · 跳过穿装":"热娜暂不可穿装";return;}
            var rena=targets[0].owner;
            int wisdom=CardExtensions.GetTag(rena,"wisdom",false);
            int inspiration=CardExtensions.GetTag(rena,"inspiration",false);
            dressText.text=$"热娜穿装 · 智慧{wisdom} + 灵感{inspiration}";
            return;
        }
        // The second card is the subject of the book. Only s1 rolls for the player.
        if(panel.Current.id==5006700&&people+locked==1){
            dressText.text=locked==1?"全队穿装 · 主角已锁定":"全队穿装 · 仅主角检定";
            return;
        }
        dressText.text=people==0?(locked>0?"全队穿装 · 全部已锁定":"全队穿装 · 请先上人"):
            "全队穿装 · "+people+" 人"+(locked>0?" · 跳过 "+locked+" 人":"");
    }
    // Order rewards can grant inspiration or wisdom, but never roll them.
    // Only the five direct recipes in 5000100 guarantee an item before the roll.
    [HideFromIl2Cpp]
    static string JewelryDressHint(P panel){
        var rite=panel.Current;
        if(rite.id is 5006145 or 5006146 or 5006147 or 5006149 or 5006150 or 5006155 or 5006156 or 5006157)
            return "订单看宝石 · 无需穿装";
        if(rite.id==5000100&&InSeat(panel,rite,3)?.id is 2000778 or 2000691 or 2000711 or 2001199 or 2001306)
            return "材料免检定 · 无需穿装";
        return null;
    }
    [HideFromIl2Cpp]
    bool SkipJewelryDress(P panel){
        string hint=JewelryDressHint(panel);
        if(hint==null)return false;
        dressText.text=hint;
        // Recalculate immediately if the player removes a special material.
        dressUntil=0;
        return true;
    }
    // Slot comments can overlap the equipment click. Keep only that click,
    // and only while both the scene and every seated card stay unchanged.
    bool dressPending,dressDuringAssign;
    IntPtr dressPlayer,dressPanel;
    int dressRound;
    readonly List<(int index,int uid,int model)> dressSeats=new();
    [HideFromIl2Cpp]
    string DressBlock(G g,float now){
        if(g.GameOver||g.riteSettling||now<ignoreClockUntil||
           (g.NextRoundMask&&g.NextRoundMask.activeInHierarchy))return "回合结算中 · 暂停穿装";
        if(g.HasCardInfoShow())return "请先关闭卡牌详情";
        if(g.CurrentDrag!=null)return "请先松开拖动的卡牌";
        if(Busy(g))return "请先关闭弹窗或背包";
        return null;
    }
    [HideFromIl2Cpp]
    bool DressSeatsMatch(P panel,bool capture){
        var slots=panel.Slots;var rite=panel.Current;
        if(slots==null||slots.Count==0)return false;
        if(capture)dressSeats.Clear();
        else if(slots.Count!=dressSeats.Count)return false;
        for(int i=0;i<slots.Count;i++){
            var seat=slots[i];
            if(!seat)return false;
            int index=seat.Index;
            if(index<0)return false;
            var state=(index,seat.Current?.uid??0,At(rite,index+1)?.uid??0);
            if(capture)dressSeats.Add(state);
            else if(dressSeats[i]!=state)return false;
        }
        return true;
    }
    [HideFromIl2Cpp]
    void TickPendingDress(float now){
        if(!dressPending)return;
        var g=G.Inst;var p=Common.Player;
        if(!g||!g.isActiveAndEnabled||p==null||p.Pointer!=dressPlayer||p.round!=dressRound||
           !g.HasRitePanelShow()||!g.ritePanel||g.ritePanel.Pointer!=dressPanel||
           g.ritePanel.Current?.Pointer!=dressRite){
            dressPending=false;dressUntil=0;return;
        }
        var panel=g.ritePanel;var rite=panel.Current;
        string blocked=DressBlock(g,now);
        if(blocked==null&&(running||homePending&&!dressDuringAssign||modal.activeSelf||InSettings()||rite.start||rite.IsCleaned||
           !DressSeatsMatch(panel,false)))blocked="事件已变化 · 取消穿装";
        if(blocked==null&&now>=dressUntil)blocked="入场提示超时 · 请重试";
        if(blocked==null&&(panel.slotPopsRunning||homePending))return;
        dressPending=false;
        if(blocked!=null){
            dressText.text=blocked;dressUntil=now+2f;
            Steward.Self.Log.LogInfo($"Team dress canceled rite={rite.id} reason={blocked}");
            return;
        }
        // Re-read equipment, locks and requirements after the comment.
        DressTeam();
    }
    // Show all useful alternatives, even if another item wins the same slot
    // in the team plan. Never move a card or run the assignment solver here.
    [HideFromIl2Cpp]
    internal static bool GearGains(G g,int key,List<Card> items,Dictionary<IntPtr,int> gains){
        var p=Common.Player;
        var panel=g.ritePanel;
        var rite=panel.Current;
        if(p==null||rite==null||rite.start||rite.IsCleaned||panel.Slots==null||JewelryDressHint(panel)!=null)return true;
        // An explicitly selected empty seat has no wearer to compare against.
        if(key>0&&InSeat(panel,rite,key)==null)return false;
        var team=new List<(S seat,Card owner,Func<Card,int> score)>();
        foreach(var (seat,owner) in DressTargets(p,panel,out _)){
            if(key>0&&key!=seat.Index+1)continue;
            var score=SlotScore(rite,seat.Index+1);
            if(score!=null)team.Add((seat,owner,score));
        }
        if(team.Count==0)return true;
        var rows=GearRows(p,team).GroupBy(row=>row.slot).ToArray();
        if(rows.Length==0)return true;
        var participants=new HashSet<int>(team.Select(t=>t.owner.uid));
        foreach(var item in items){
            if(item==null||participants.Contains(item.uid)||!CardExtensions.IsHandCard(item))continue;
            var cc=CC.SafeGetController(item);
            if(cc&&cc.slot!=null)continue;
            int best=0;
            foreach(var group in rows){
                if(CardExtensions.GetTag(item,group.Key,false)<=0)continue;
                foreach(var row in group)best=Math.Max(best,UpgradeGain(row,item));
            }
            if(best>0)gains[item.Pointer]=best;
        }
        return true;
    }
    // Each row is a person's equipment slot. Each real column is one unique
    // hand card. A zero-cost spare column lets a row keep its current item.
    [HideFromIl2Cpp]
    static List<(S seat,Card owner,Card item,Card old,int gain)> TeamPlan(Player p,
        List<(S seat,Card owner,Func<Card,int> score)> team,HashSet<(int,int)> rejected){
        var result=new List<(S,Card,Card,Card,int)>();
        var rows=GearRows(p,team);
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
        foreach(string kind in rows.Select(row=>row.slot).Distinct()){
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
                int gain=UpgradeGain(row,item);
                if(gain<=0)continue;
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
    [HideFromIl2Cpp]
    static bool HasRepeatedSlot(Card owner,Card item){
        var slots=owner.equip_slots;
        for(int j=1;slots!=null&&j<slots.Count;j++){
            string slot=slots[j];
            if(string.IsNullOrEmpty(slot)||slot=="jewel")continue;
            for(int k=0;k<j;k++)
                if(slots[k]==slot&&CardExtensions.GetTag(item,slot,false)>0)return true;
        }
        return false;
    }
    // FindEquip returns the first item even when the owner has two accessory
    // slots. Follow the native choice first, then count distinct direct items
    // of that type. Nested gems and story attachments do not fill a gear slot.
    [HideFromIl2Cpp]
    static Card WornGear(Card owner,string slot,int index){
        var first=CardExtensions.FindEquip(owner,slot);
        if(first==null||index==0)return first;
        var slots=owner.equip_slots;
        int previous=0;
        for(int j=0;j<index;j++)if(slots[j]==slot)previous++;
        if(previous==0)return first;
        var direct=owner.equips;
        var seen=new HashSet<int>{first.uid};
        for(int j=0;direct!=null&&j<direct.Count;j++){
            var item=direct[j];
            if(item==null||item.uid<=0||!seen.Add(item.uid)||
               CardExtensions.GetTag(item,"equipment",false)<=0||
               CardExtensions.GetTag(item,slot,false)<=0)continue;
            if(--previous==0)return item;
        }
        return null;
    }
    [HideFromIl2Cpp]
    static List<(S seat,Card owner,Func<Card,int> score,string slot,Card old,int baseline)> GearRows(Player p,
        List<(S seat,Card owner,Func<Card,int> score)> team){
        var rows=new List<(S,Card,Func<Card,int>,string,Card,int)>();
        foreach(var (seat,owner,score) in team){
            if(UnequipLocked(p,owner))continue;
            var slots=owner.equip_slots;
            for(int j=0;slots!=null&&j<slots.Count;j++){
                string slot=slots[j];
                if(string.IsNullOrEmpty(slot)||slot=="jewel")continue;
                var old=WornGear(owner,slot,j);
                if(old!=null&&CardExtensions.GetTag(old,"equipment",false)<=0)continue;
                rows.Add((seat,owner,score,slot,old,old==null?0:score(old)));
            }
        }
        return rows;
    }
    [HideFromIl2Cpp]
    static int UpgradeGain((S seat,Card owner,Func<Card,int> score,string slot,Card old,int baseline) row,Card item){
        int points=row.score(item);
        int gain=points-row.baseline;
        return points>0&&gain>0&&CardExtensions.CanEquip(row.owner,item,out int current)&&
            current==(row.old?.uid??0)?gain:0;
    }
    // A seated character lives in the event, not in the hand. Only move the
    // equipment. The controller removes the hand view and clears its selection.
    [HideFromIl2Cpp]
    static bool PutOn(G g,Player p,S seat,Card owner,Card item,Card old){
        if(UnequipLocked(p,owner)||!InCards(p,item)||!CardExtensions.CanEquip(owner,item,out int current)||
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
        if(dressPending){
            dressPending=false;dressUntil=0;refresh=0;
            return;
        }
        if(!g||p==null||!g.HasRitePanelShow()||running||modal.activeSelf||InSettings())return;
        var panel=g.ritePanel;var rite=panel.Current;
        if(rite==null)return;
        dressRite=rite.Pointer;dressUntil=Time.unscaledTime+3.5f;
        if(homePending&&!panel.slotPopsRunning){dressText.text="正在上人 · 请稍后穿装";dressUntil=Time.unscaledTime+.6f;return;}
        string blocked=DressBlock(g,Time.unscaledTime);
        if(blocked!=null){
            dressText.text=blocked;
            Steward.Self.Log.LogInfo($"Team dress blocked rite={rite.id} reason={blocked}");
            return;
        }
        if(rite.start||rite.IsCleaned){dressText.text="任务已开始或已结束";return;}
        if(SkipJewelryDress(panel))return;
        var targets=DressTargets(p,panel,out int locked);
        if(targets.Count==0){
            if(rite.id==5000100){dressText.text=locked>0?"热娜已锁定 · 跳过穿装":"热娜暂不可穿装";return;}
            if(rite.id==5006700&&locked==1){dressText.text="主角已锁定 · 仅主角检定";return;}
            dressText.text=locked>0?"已跳过 "+locked+" 名锁定人物":"请先放入可穿装的人物";
            return;
        }
        if(panel.slotPopsRunning){
            if(!DressSeatsMatch(panel,true)){dressText.text="卡槽刷新中 · 请重试";return;}
            dressPlayer=p.Pointer;dressPanel=panel.Pointer;dressRound=p.round;
            // The native queue can show each participant's line for five
            // seconds. In 5000601, s2, s3 and s4 can each suggest intel.
            dressDuringAssign=homePending;dressPending=true;
            dressUntil=Time.unscaledTime+1f+5f*Math.Min(4,targets.Count+locked);
            dressText.text="提示后穿装 · 再点取消";
            Steward.Self.Log.LogInfo($"Team dress queued rite={rite.id} people={targets.Count}");
            return;
        }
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
            // A swap can free an upgrade for a teammate. Filling the last free
            // accessory slot can also unlock a native swap of the first one.
            bool again=true;
            for(int pass=0;again&&pass<=team.Count;pass++){
                again=false;
                var plan=TeamPlan(p,team,rejected);
                foreach(var choice in plan){
                    var seat=choice.seat;var owner=choice.owner;
                    if(Common.Player?.Pointer!=p.Pointer||p.round!=day||!g.HasRitePanelShow()||
                       panel.Current?.Pointer!=rite.Pointer||g.riteSettling||g.GameOver||
                       !CanDressHere(rite,seat,owner)){
                        dressText.text="事件已变化 · 已停止";return;
                    }
                    if(!PutOn(g,p,seat,owner,choice.item,choice.old)){
                        rejected.Add((owner.uid,choice.item.uid));again=true;
                        log.Add($"s{seat.Index+1} rejected {choice.item.uid}");continue;
                    }
                    count++;gain+=choice.gain;
                    changed[owner.uid]=owner;
                    if(!again&&(choice.old!=null||HasRepeatedSlot(owner,choice.item)))again=true;
                    log.Add($"s{seat.Index+1} {owner.id} +{choice.gain} item={choice.item.id}/{choice.item.uid}");
                }
            }
            dressText.text=count>0?(locked>0?$"穿 {count} 件 · +{gain} · 跳过 {locked} 人":$"提升 {changed.Count} 人 · {count} 件 · +{gain}"):
                rejected.Count>0?"装备不符合卡槽要求":locked>0?$"暂无提升 · 跳过 {locked} 人":"全队暂无可提升装备";
            if(rite.id==5000100&&(count>0||rejected.Count==0))
                dressText.text=count>0?$"热娜穿装 · {count} 件 · +{gain}":"智慧和灵感暂无提升";
            Steward.Self.Log.LogInfo($"Team dress rite={rite.id} people={changed.Count}/{targets.Count} locked={locked} items={count} gain={gain} "+string.Join(", ",log));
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
    static List<(Card owner,Card item)> GearInHand(Player p,HashSet<int> skippedLocks=null){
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
            bool protect=UnequipLocked(p,person);
            var slots=person.equip_slots;
            for(int j=0;slots!=null&&j<slots.Count;j++){
                var slot=slots[j];
                if(string.IsNullOrEmpty(slot)||slot=="jewel")continue;
                var item=WornGear(person,slot,j);
                if(item==null||item.uid<=0||CardExtensions.GetTag(item,"equipment",false)<=0||
                   !unavailable.Add(item.uid))continue;
                if(protect)skippedLocks?.Add(person.uid);
                else result.Add((person,item));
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
        var protectedPeople=new HashSet<int>();
        try{
            foreach(var (owner,item) in GearInHand(p,protectedPeople)){
                if(Common.Player?.Pointer!=p.Pointer||p.round!=day||g.riteSettling||g.GameOver)break;
                if(!CardExtensions.ContainsEquip(owner,item))continue;
                if(UnequipLocked(p,owner)){protectedPeople.Add(owner.uid);continue;}
                ReturnGear(p,owner,item);
                count++;
                if(changed.Add(owner.uid))g.RequestUpdateRite(owner);
                int bag=item.bag>=0&&item.bag<4?item.bag:p.BagIndex;
                g.cardDropManager.BackToHandOrBag(item,bag,0,true);
            }
            int kept=protectedPeople.Count;
            unloadText.text=kept==0?(count==0?"暂无可卸":"已卸 "+count+" 件"):
                count==0?"跳过 "+kept+" 人":"卸 "+count+" · 锁 "+kept;
            Steward.Self.Log.LogInfo($"Unequip day={day} people={changed.Count} items={count} locked={kept}");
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
            if(!SweepEnabled(id))continue;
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
                if(!priority.Contains(taskId)||!SweepEnabled(taskId))return;
                phase=Phase.Fill;deadline=now+18;delay=now+OpenInterval;
                pendingSeats.Clear();
                homePool=null;passUid=visitGoldUid=-1;awaitingOpen=true;openUntil=now+1.5f;
                ResetHomeBonus();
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
        if(panel.slotPopsRunning){
            if(taskId==5000001||BookHunt(taskId)&&panel.Current.id==taskId)AdvanceHouseGreeting(panel,panel.Current);
            return;
        }
        if(panel.Slots==null||panel.Slots.Count==0)return;
        var rite=panel.Current;
        if(rite.id!=taskId||!Eligible(rite)){FinishSweep("任务状态已变");return;}
        if(BookHunt(taskId)&&HuntVisitorChanged(panel,rite)){FinishSweep("淘书人选已变");return;}
        if(visitView!=null&&WaitingForVisitCard(g,rite,now))return;
        if(taskId==5000001){
            var state=HomeStep(g,panel,rite);
            if(state==HomeState.Changed)FinishSweep("请检查人选");
            else if(state==HomeState.Done||state==HomeState.Unavailable||state==HomeState.Bonus)
                SubmitStaffed(g,panel,rite);
            return;
        }
        FillStep(g,panel,rite);
    }
    [HideFromIl2Cpp]
    static bool HandViewFree(Card card,gameplay::CardController view){
        if(!view||view.slot==null)return true;
        // On cancel Unity destroys the slot, but cards in the hidden bag can
        // retain its wrapper until that bag is opened. Never detach a live slot.
        var old=view.slot.TryCast<S>();
        if(old is null||old||view.card?.Pointer!=card.Pointer||!CardExtensions.IsHandCard(card))return false;
        var g=G.Inst;
        return g&&g.hide&&view.transform.parent?.Pointer==g.hide.Pointer;
    }
    [HideFromIl2Cpp]
    bool ReadyForDrop(G g,Card card){
        // For a manual assignment, bind only this off-screen card. Changing
        // the selected bag redraws the entire hand and triggers a save.
        if(!homePending||(uint)card.bag>=4||card.bag==Common.Player.BagIndex||!g.hide)return Ready(g,card);
        if(!g.HasRitePanelShow()||g.ritePanel.Current?.Pointer!=homeRite||g.ritePanel.slotPopsRunning||
           Common.Player?.Pointer!=homeOwner||Common.Player.round!=homeDay||Busy(g)||!CardExtensions.IsHandCard(card))return false;
        var view=card.gameObject?CC.SafeGetController(card):g.AddCard(card,false);
        if(view&&view.card?.Pointer==card.Pointer&&card.gameObject&&CC.SafeGetController(card)?.Pointer==view.Pointer){
            if(!HandViewFree(card,view))return false;
            if(view.slot!=null)view.slot=null;
            if(view.slot==null)return true;
        }
        return Ready(g,card);
    }
    [HideFromIl2Cpp]
    static bool Ready(G g,Card card){
        if(!CardExtensions.IsCurrentHandCard(card)){
            int index=card.bag;
            if((uint)index<4&&index!=Common.Player.BagIndex){
                var toggle=g.GetBagToggle(index);
                if(toggle)toggle.isOn=true;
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
            Card Pick(int k)=>Seated(k)??(plan!=null&&plan.TryGetValue(k,out int id)?pool.First(c=>c.uid==id):null);
            if(!MintPair(Pick(1),Pick(2))){
                var guard=Pick(4);var item=Seated(5);
                int dice=guard==null?0:CardExtensions.GetTag(guard,"social",false)+CardExtensions.GetTag(guard,"conceal",false);
                if(item!=null)dice+=2*CardExtensions.GetTag(item,"social",false);
                if(dice<2){EndTask(g,"善后骰不足");return;}
            }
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
            if(k==2&&BookHunt(taskId))HuntGreeting(panel,c.uid);
            delay=Time.unscaledTime+StepInterval;return;
        }
        if(people.Any(k=>!slots.ContainsKey(k)||(Empty(k)&&Required(k)))){
            EndTask(g,"人物槽未就绪");return;
        }
        if(taskId==5001001||taskId==5000133||taskId is >=5003020 and <=5003026){
            SubmitStaffed(g,panel,rite);return;
        }
        if(pay){
            if(!PaymentReady(g,coins))return;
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

public partial class Board {
    Text madnessLabel;
    Button madnessButton;
    IntPtr madnessOwner;
    int madnessDay,madnessCount;
    float nextMadnessClick;
    [HideFromIl2Cpp]
    void BuildMadnessControls(){
        var row=Node(advancedMenu.transform,"ClearMadness",12,233,286,43);
        madnessLabel=LedgerButton(row,"消除 1 张疯狂",ClearMadness,false);
        madnessButton=row.GetComponent<Button>();
    }
    // Only the stackable status card is eligible. Never match names, tags or equipment.
    // A slotted card can still be in Player.cards while the hand view is rebuilding.
    [HideFromIl2Cpp]
    static List<Card> MadnessInHand(G g,Player p){
        var free=new List<Card>();var hand=p.cards;
        for(int i=0,n=hand?.Count??0;i<n;i++){
            var c=hand[i];
            if(c!=null&&c.id==MadnessId)free.Add(c);
        }
        FilterFreeStatuses(g,p,free,true);
        return free.OrderBy(c=>c.bag==p.BagIndex?0:1).ThenBy(c=>c.count).ThenBy(c=>c.uid).ToList();
    }
    [HideFromIl2Cpp]
    static void FilterFreeStatuses(G g,Player p,List<Card> free,bool checkRites){
        if(free.Count==0)return;
        var used=new HashSet<int>();
        if(p.ithink_card!=null)used.Add(p.ithink_card.uid);
        // Availability has already removed all occupied UIDs for the filtered turn review.
        var rites=checkRites?p.rites:null;
        for(int i=0,n=rites?.Count??0;i<n;i++){
            var r=rites[i];if(r==null||r.IsCleaned)continue;
            var cards=r.cards;
            for(int j=0,m=cards?.Count??0;j<m;j++){
                var c=cards[j];if(c!=null)used.Add(c.uid);
            }
        }
        if(g.HasRitePanelShow()&&g.ritePanel){
            var slots=g.ritePanel.Slots;
            for(int i=0,n=slots?.Count??0;i<n;i++){
                var slot=slots[i];
                if(slot&&slot.Current!=null)used.Add(slot.Current.uid);
            }
        }
        free.RemoveAll(c=>{
            if(c.uid<=0||c.count<=0||!CardExtensions.IsHandCard(c))return true;
            var ctl=c.gameObject?CC.SafeGetController(c):null;
            return (ctl&&ctl.slot!=null)||!used.Add(c.uid);
        });
    }
    [HideFromIl2Cpp]
    void ShowMadness(int count,string message=null){
        madnessCount=count;
        madnessLabel.text=message??("消除 1 张疯狂 · 剩 "+count+" 张");
        madnessButton.interactable=count>0;
    }
    [HideFromIl2Cpp]
    void OpenMadness(){
        var p=Common.Player;var g=G.Inst;
        if(!g||p==null){ShowMadness(0,"请重新打开高级功能");return;}
        madnessOwner=p.Pointer;madnessDay=p.round;
        try{ShowMadness(MadnessInHand(g,p).Sum(c=>c.count));}
        catch(Exception e){ShowMadness(0,"无法读取疯狂牌");Steward.Self.Log.LogWarning("Read madness: "+e.Message);}
    }
    [HideFromIl2Cpp]
    void ClearMadness(){
        float now=Time.unscaledTime;
        if(!advancedMenu.activeInHierarchy||now<nextMadnessClick||madnessCount<=0)return;
        var p=Common.Player;var g=G.Inst;
        bool SameDay()=>g&&g==G.Inst&&g.isActiveAndEnabled&&!g.GameOver&&p!=null&&
            p.Pointer==madnessOwner&&Common.Player?.Pointer==madnessOwner&&p.round==madnessDay;
        if(!SameDay()){ShowMadness(0,"存档或回合已变，请重开此页");return;}
        if(running||homePending||modal.activeSelf||now<ignoreClockUntil||Busy(g)||g.HasCardInfoShow()||
           (g.NextRoundMask&&g.NextRoundMask.activeInHierarchy)||
           (g.HasRitePanelShow()&&(!g.ritePanel||g.ritePanel.Current==null||g.ritePanel.slotPopsRunning))){
            madnessLabel.text="请等当前操作结束后再试";return;
        }
        nextMadnessClick=now+.05f;
        try{
            var free=MadnessInHand(g,p);
            int total=free.Sum(c=>c.count);
            if(total!=madnessCount){ShowMadness(total);return;}
            var c=free[0];
            // RemoveCard consumes the entire stack. Only use it for the last card.
            if(c.count>1){
                int left=c.count-1;
                c.count=left;
                if(c.count!=left)throw new InvalidOperationException("Madness count unchanged");
            }else{
                g.RemoveCard(c);
                if(InCards(p,c))throw new InvalidOperationException("Madness remained in hand");
            }
            if(!SameDay()){ShowMadness(0,"存档或回合已变，请重开此页");return;}
            refresh=0;
            ShowMadness(total-1,total==1?"疯狂已消除 · 剩 0 张":null);
            try{g.NeedUpdateHandCards=true;g.UpdateCardNumber();}
            catch(Exception e){Steward.Self.Log.LogWarning("Madness display: "+e.Message);}
            try{g.RequestSavePlayer();}
            catch(Exception e){ShowMadness(0,"已消除 1 张，请手动存档");Steward.Self.Log.LogError(e);}
            Steward.Self.Log.LogInfo($"Cleared one madness day={p.round} remaining={total-1}");
        }catch(Exception e){
            ShowMadness(0,"请重开此页检查疯狂牌");Steward.Self.Log.LogError(e);
        }
    }
}

// Handled independently of the turn button, the sweep and the normal result fast-forward.
internal static class ThoughtHooks {
    internal const int RiteId=5000002,Future=7099999,Gold=1,Intel=2,Both=Gold|Intel;
    internal static IntPtr prompt,recipient,dayPlayer;
    internal static int promptRound,dayRound;
    internal static bool canFilter;
    internal static int Mode {
        get{int mode=Steward.thoughtMode.Value;return mode>=0&&mode<=Both?mode:-1;}
    }
    internal static int Enabled(Player p){
        int mode=Mode;
        if(mode>=0)return mode;
        return p!=null&&PlayerExtensions.GetCounter(p,Future)>0?Both:0;
    }
    internal static void Install(){
        var h=new HarmonyLib.Harmony("local.sultan.daily.thought");
        bool Attach(Type type,string method,string handler){
            try{
                h.Patch(HarmonyLib.AccessTools.Method(type,method),
                    postfix:new HarmonyLib.HarmonyMethod(typeof(ThoughtHooks),handler));
                return true;
            }catch(Exception e){
                Steward.Self.Log.LogWarning("Thought hook "+method+" unavailable: "+e.Message);
                return false;
            }
        }
        Attach(typeof(gameplay::Prompt),"Do",nameof(AfterPrompt));
        Attach(typeof(gameplay::EventTriggerExtensions),"OnRoundBeginBa",nameof(AfterDayStart));
        canFilter=Attach(typeof(TimingRoundBase),"IsValid",nameof(FilterFuture));
    }
    // Never substitute a controller-wide click. Pin a specific native result and its player.
    internal static void AfterPrompt(gameplay::Prompt __instance,OperationContext __0){
        prompt=IntPtr.Zero;
        try{
            if(!Steward.fastThought.Value||__instance?.id is not string id||
               !id.StartsWith("5000002_prompt_",StringComparison.Ordinal)||
               (__0?.rite!=null&&__0.rite.id!=RiteId))return;
            var g=G.Inst;var p=Common.Player;
            var dialog=g?g.promptController:null;
            if(!dialog||p==null||dialog.showPromise==null)return;
            recipient=p.Pointer;promptRound=p.round;prompt=dialog.showPromise.Pointer;
        }catch{prompt=IntPtr.Zero;}
    }
    // Observers only. Never put extra work or a promise in the game's round transition.
    internal static void AfterDayStart(gameplay::EventTrigger __0){
        try{
            var g=G.Inst;var p=Common.Player;
            if(!g||p==null||__0==null||g.EventTrigger?.Pointer!=__0.Pointer)return;
            dayPlayer=p.Pointer;dayRound=p.round;
        }catch{dayPlayer=IntPtr.Zero;}
    }
    // Timings.SetIdentify uses eventId*100 + timing index. Only the combined Future
    // event conflicts with separate switches. Keep its saved perk and native timer intact.
    internal static void FilterFuture(TimingRoundBase __instance,ref bool __result){
        try{
            if(!__result||Mode is not (0 or Gold or Intel))return;
            if(__instance.id==539999900&&__instance.Timing=="round_begin_ba")__result=false;
        }catch{/* unknown game build: leave the original timing alone */}
    }
}

public partial class Board {
    GameObject thoughtMenu;
    Text thoughtNext,thoughtGold,thoughtIntel,thoughtStatus;
    [HideFromIl2Cpp]
    void BuildThoughtSettings(){
        thoughtMenu=Node(menu.transform,"ThoughtOptions",0,0,350,402);
        PageHeading(thoughtMenu,350,"俺寻思");
        var t=thoughtMenu.transform;
        thoughtNext=SettingRow(Node(t,"Continue",12,52,326,42),"普通提示自动继续",()=>{
            Steward.fastThought.Value=!Steward.fastThought.Value;DrawThoughtSettings();
        });
        thoughtGold=SettingRow(Node(t,"Gold",12,100,326,42),"自动俺寻思 · 金币",()=>ToggleThought(ThoughtHooks.Gold));
        thoughtIntel=SettingRow(Node(t,"Intel",12,148,326,42),"自动俺寻思 · 情报",()=>ToggleThought(ThoughtHooks.Intel));
        thoughtStatus=Label(Node(t,"Status",12,195,326,30),"",16,gold,Anchor.Center);
        LedgerButton(Node(t,"Both",12,230,158,41),"两项都开",()=>SetThoughtMode(ThoughtHooks.Both),true,17);
        LedgerButton(Node(t,"Follow",180,230,158,41),"跟随存档",()=>SetThoughtMode(-1),false,17);
        Label(Node(t,"Note",10,277,330,57),"次日起自动生成日常，不扣手牌\n同类未完成时不重复，清扫开关另设",16,muted,Anchor.Center);
        LedgerButton(Node(t,"Back",12,346,158,44),"返回",BackFromSettings,false);
        LedgerButton(Node(t,"Done",180,346,158,44),"完成",()=>menu.SetActive(false),true);
        thoughtMenu.SetActive(false);
    }
    [HideFromIl2Cpp]
    void ToggleThought(int bit)=>SetThoughtMode(ThoughtHooks.Enabled(Common.Player)^bit);
    [HideFromIl2Cpp]
    void SetThoughtMode(int mode){
        Steward.thoughtMode.Value=mode;DrawThoughtSettings();
    }
    [HideFromIl2Cpp]
    void DrawThoughtSettings(){
        void Draw(Text label,bool on){label.text=on?"开启":"关闭";SetChoice(label,on);}
        int mask=ThoughtHooks.Enabled(Common.Player);
        Draw(thoughtNext,Steward.fastThought.Value);
        Draw(thoughtGold,(mask&ThoughtHooks.Gold)!=0);
        Draw(thoughtIntel,(mask&ThoughtHooks.Intel)!=0);
        thoughtStatus.text=ThoughtHooks.Mode<0?"跟随当前存档的「未来视」设置":
            !ThoughtHooks.canFilter&&mask!=ThoughtHooks.Both&&PlayerExtensions.GetCounter(Common.Player,ThoughtHooks.Future)>0?
            "请同时关闭「未来视」的自动俺寻思":"已独立设置 · 本机所有存档";
    }
}

public partial class Board {
    float nextThoughtCheck,thoughtDue,thoughtWaitUntil,thoughtContinueAt;
    IntPtr thoughtPlayer,thoughtCandidate,thoughtHandled;
    int thoughtDay,thoughtPending,thoughtWaiting;
    bool thoughtError;
    GameObject thinkAnchor;
    gameplay::ThinkController thinkView;
    IntPtr bubbleTicket,bubbleOwner;
    int bubbleDay;
    float bubbleDue;
    bool bubbleError;
    [HideFromIl2Cpp]
    void TickThought(float now){
        nextThoughtCheck=now+.12f;
        try{
            var g=G.Inst;var p=Common.Player;
            if(!g||p==null||g.GameOver){
                thoughtPlayer=thoughtCandidate=thoughtHandled=ThoughtHooks.prompt=IntPtr.Zero;
                thinkAnchor=null;thinkView=null;bubbleTicket=IntPtr.Zero;
                thoughtWaiting=thoughtPending=0;ThoughtHooks.dayPlayer=IntPtr.Zero;return;
            }
            if(!g.isActiveAndEnabled)return;
            ObserveThoughtDay(g,p,now);
            if(Steward.fastThought.Value)ContinueThought(g,p,now);
            else bubbleTicket=IntPtr.Zero;
        }catch(Exception e){
            thoughtWaiting=thoughtPending=0;ThoughtHooks.prompt=IntPtr.Zero;
            nextThoughtCheck=now+1;
            if(!thoughtError){thoughtError=true;Steward.Self.Log.LogWarning("Manual thought fallback: "+e);}
        }
    }
    [HideFromIl2Cpp]
    bool WatchThinkBubble(G g,Player p,float now){
        try{
            var anchor=g.IThink;
            if(!anchor||!anchor.activeInHierarchy){bubbleTicket=IntPtr.Zero;return false;}
            if(thinkAnchor!=anchor||!thinkView){
                thinkAnchor=anchor;
                thinkView=anchor.GetComponentInChildren(Il2CppType.Of<gameplay::ThinkController>(),true)?.TryCast<gameplay::ThinkController>();
                bubbleTicket=IntPtr.Zero;
            }
            if(!thinkView||!thinkView.isActiveAndEnabled||!thinkView.Pop||!thinkView.Pop.activeInHierarchy||
               thinkView.PopPromise==null){bubbleTicket=IntPtr.Zero;return false;}
            var ticket=thinkView.PopPromise.Pointer;
            if(ticket==IntPtr.Zero)return false;
            if(ticket!=bubbleTicket){
                bubbleTicket=ticket;bubbleOwner=p.Pointer;bubbleDay=p.round;bubbleDue=now+.35f;
            }
            return true;
        }catch(Exception e){
            bubbleTicket=IntPtr.Zero;
            if(!bubbleError){bubbleError=true;Steward.Self.Log.LogWarning("Think bubble unavailable: "+e.Message);}
            return false;
        }
    }
    // Only expire this visible bubble's timer. ThinkController.Update owns the
    // animation and completion callback. Never click, resolve a promise or change global timing.
    [HideFromIl2Cpp]
    void AdvanceThinkBubble(G g,Player p,float now){
        if(now<bubbleDue||bubbleOwner!=p.Pointer||bubbleDay!=p.round)return;
        try{
            if(g.HasCardInfoShow()||g.HasRitePanelShow()||(g.NextRoundMask&&g.NextRoundMask.activeInHierarchy)||
               !thinkView||!thinkView.Pop||!thinkView.Pop.activeInHierarchy||thinkView.PopPromise?.Pointer!=bubbleTicket||
               (thinkView.rite!=null&&thinkView.rite.id!=ThoughtHooks.RiteId))return;
            float lifetime=GameApplication.datapool?.config?.variable?.pop_show_time??5f;
            if(float.IsNaN(lifetime)||float.IsInfinity(lifetime))return;
            thinkView.PopShowStartTime=Time.time-Math.Max(5f,lifetime)-.25f;
            bubbleDue=float.PositiveInfinity;
            Steward.Self.Log.LogInfo("Think bubble advanced day="+p.round);
        }catch(Exception e){
            bubbleDue=float.PositiveInfinity;
            if(!bubbleError){bubbleError=true;Steward.Self.Log.LogWarning("Manual think bubble: "+e.Message);}
        }
    }
    [HideFromIl2Cpp]
    void ContinueThought(G g,Player p,float now){
        var panel=g.riteResultPanel;
        bool result=panel&&panel.isActiveAndEnabled&&!panel.noShow;
        bool popup=g.promptController&&g.promptController.isActiveAndEnabled;
        bool bubble=WatchThinkBubble(g,p,now);
        if(!result&&!popup){thoughtCandidate=thoughtHandled=IntPtr.Zero;if(!bubble)return;}
        if(running||homePending||modal.activeSelf||InSettings()||g.CurrentDrag!=null||g.HasBagPanelShow()||
           (g.confirmController&&g.confirmController.isActiveAndEnabled)||
           (g.optionController&&g.optionController.isActiveAndEnabled)||
           (g.promptChangeNameController&&g.promptChangeNameController.isActiveAndEnabled)||
           (g.storyController&&g.storyController.isActiveAndEnabled))return;
        if(result){
            var intro=panel.riteResultDicePromptController;var count=panel.riteResultDiceCountPromptController;
            if(panel.rite?.id!=ThoughtHooks.RiteId||panel.waitingDice||
               (intro&&intro.IsShowing)||(count&&count.IsShowing))return;
        }
        if(bubble&&!popup){
            if(panel&&panel.isActiveAndEnabled&&panel.waitingDice)return;
            AdvanceThinkBubble(g,p,now);
            return;
        }
        IntPtr ticket;
        if(popup){
            ticket=ThoughtHooks.prompt;
            if(ticket==IntPtr.Zero||p.Pointer!=ThoughtHooks.recipient||p.round!=ThoughtHooks.promptRound||
               g.promptController.showPromise?.Pointer!=ticket)return;
        }else{
            if(!result||!panel.showWaiting||panel.finalPromise==null||panel.waitingPromise==null||
               (panel.textResult&&panel.textResult.isActiveAndEnabled&&!panel.textResult.TypeDone))return;
            ticket=panel.waitingPromise.Pointer;
        }
        if(ticket==thoughtHandled)return;
        if(ticket!=thoughtCandidate){thoughtCandidate=ticket;thoughtContinueAt=now+.35f;return;}
        if(now<thoughtContinueAt)return;
        thoughtHandled=ticket;
        if(popup){ThoughtHooks.prompt=IntPtr.Zero;g.promptController.OnConfirm();}
        else panel.DoNext();
    }
    [HideFromIl2Cpp]
    static int ThoughtLock(int bit)=>bit==ThoughtHooks.Gold?7000115:7000116;
    // Count hidden/queued rites too, not just the rows currently visible on the board.
    [HideFromIl2Cpp]
    static int ActiveThoughts(Player p){
        int active=0;var rites=p.rites;
        for(int i=0,n=rites.Count;i<n&&active!=ThoughtHooks.Both;i++){
            var r=rites[i];if(r==null||r.IsCleaned)continue;
            active|=r.id switch{
                5003020 or 5003022 or 5003024 or 5003025 or 5003026=>ThoughtHooks.Gold,
                5003021 or 5003023=>ThoughtHooks.Intel,_=>0};
        }
        return active;
    }
    [HideFromIl2Cpp]
    static int AvailableThoughts(Player p,int mask){
        if(PlayerExtensions.GetCounter(p,7000115)>0)mask&=~ThoughtHooks.Gold;
        if(PlayerExtensions.GetCounter(p,7000116)>0)mask&=~ThoughtHooks.Intel;
        return mask==0?0:mask&~ActiveThoughts(p);
    }
    [HideFromIl2Cpp]
    bool ConfirmThought(G g,Player p,float now){
        int bit=thoughtWaiting;
        if((ActiveThoughts(p)&bit)==0)return false;
        thoughtWaiting=0;
        // Set the native lock only after the corresponding rite is actually present.
        int key=ThoughtLock(bit);
        if(PlayerExtensions.GetCounter(p,key)<1)PlayerExtensions.SetCounter(p,key,1);
        g.RequestSavePlayer();
        Steward.Self.Log.LogInfo($"Thought day={p.round} pool={bit} generated");
        thoughtDue=now+.18f;
        return true;
    }
    [HideFromIl2Cpp]
    void ObserveThoughtDay(G g,Player p,float now){
        bool changed=p.Pointer!=thoughtPlayer||p.round!=thoughtDay;
        bool signal=ThoughtHooks.dayPlayer==p.Pointer&&ThoughtHooks.dayRound==p.round;
        if(signal)ThoughtHooks.dayPlayer=IntPtr.Zero;
        if(changed){
            // Loading, rolling back or merely changing settings cannot reroll today's pool.
            bool advanced=thoughtPlayer!=IntPtr.Zero&&p.round==thoughtDay+1&&(p.Pointer==thoughtPlayer||signal);
            thoughtPlayer=p.Pointer;thoughtDay=p.round;thoughtWaiting=0;
            thoughtCandidate=thoughtHandled=IntPtr.Zero;
            thoughtPending=advanced?ThoughtHooks.Enabled(p):0;thoughtDue=now+.45f;
        }
        // The game can update round before the preceding day's locks are released.
        if(signal&&thoughtPending!=0)thoughtPending=AvailableThoughts(p,thoughtPending);
        if(thoughtWaiting!=0){
            if(ConfirmThought(g,p,now)||now<thoughtWaitUntil)return;
            Steward.Self.Log.LogWarning($"Thought day={p.round} pool={thoughtWaiting} not confirmed; no retry");
            thoughtWaiting=0;
        }
        if(thoughtPending==0||now<thoughtDue)return;
        if(homePending||running||modal.activeSelf||InSettings()||g.HasRitePanelShow()||g.HasCardInfoShow()||
           (g.NextRoundMask&&g.NextRoundMask.activeInHierarchy)||p.ithink_card!=null||Busy(g)){
            thoughtDue=now+.3f;return;
        }
        // Recheck after native day events and after any manual action. Each pool gets one
        // attempt per day, with no user input or dependency on a sweep being enabled.
        if(PlayerExtensions.GetCounter(p,7000060)<2){thoughtPending=0;return;}
        thoughtPending=AvailableThoughts(p,thoughtPending&ThoughtHooks.Enabled(p));
        if(thoughtPending==0)return;
        int next=(thoughtPending&ThoughtHooks.Gold)!=0?ThoughtHooks.Gold:ThoughtHooks.Intel;
        thoughtPending&=~next;
        var loot=new gameplay::GenLoot();
        loot.Values.Add(next==ThoughtHooks.Gold?6000501:6000502);
        var ops=new Operations();
        ops.operations.Add(loot.Cast<IOperation>());
        var context=new OperationContext(new TimingContext("round_begin_ba",p.round));
        thoughtWaiting=next;thoughtWaitUntil=now+6;
        gameplay::OperationsExtensions.Start(ops,context);
        if(Common.Player?.Pointer==thoughtPlayer&&p.round==thoughtDay)ConfirmThought(g,p,now);
    }
}

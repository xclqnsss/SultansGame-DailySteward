// Copyright (C) 2026 xclqnsss
// SPDX-License-Identifier: GPL-3.0-only
extern alias gameplay;
using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Shop=gameplay::PointShopController;
using Stock=Il2CppSystem.Collections.Generic.List<UpgradeNode>;
using Obj=UnityEngine.Object;

[BepInPlugin("local.sultan.fatefilters","Fate Filters","1.0.0")]
public sealed class FateFilters:BasePlugin {
    static FateFilters plugin;
    static Shop shop;
    static Stock original,visible;
    static readonly string[] names={"人物","事件","装备","道具","增益","苏丹卡","只看已激活","只看未激活"};
    static readonly Toggle[] filters=new Toggle[8];
    static readonly TMP_Text[] texts=new TMP_Text[8];
    static int mask,state,wait;
    static bool busy,failed;
    static float next;
    static int signature;
    public override void Load(){
        plugin=this;
        var h=new Harmony("local.sultan.fatefilters");
        HarmonyMethod Hook(string name)=>new HarmonyMethod(typeof(FateFilters),name);
        h.Patch(AccessTools.Method(typeof(Shop),"OnEnable"),prefix:Hook(nameof(Opening)));
        h.Patch(AccessTools.Method(typeof(Shop),"RefreshItemContainer"),
            prefix:Hook(nameof(Before)),postfix:Hook(nameof(After)));
        AddComponent<FateFilterClock>();
    }
    // Category bits can overlap when an item also opens a story or changes a character.
    internal static int Types(int id)=>id switch {
        >=3300002 and <=3300006 or 3300036=>1,
        3300016 or 3300017 or 3300025 or 3300026 or >=3300027 and <=3300029=>1|16,
        3300007 or 3300049=>2|8,
        3300042=>2,
        >=3300022 and <=3300024 or 3300032 or 3300033 or >=3300050 and <=3300052=>4,
        3300030 or 3300031 or 3300037 or >=3300043 and <=3300047=>8,
        >=3300009 and <=3300015 or >=3300018 and <=3300021 or 3300034 or 3300035=>16,
        >=3300038 and <=3300041=>32,
        3300048=>8|32,
        _=>0
    };
    internal static bool Match(int id,int categories,int activation,bool owned,int value)=>
        (categories==0||(Types(id)&categories)!=0)&&
        (activation==0||(owned&&(activation==1?value>0:value==0)));
    static bool Same(Shop s)=>shop&&s&&s.Pointer==shop.Pointer;
    static void Restore(){
        if(shop&&original!=null&&visible!=null&&shop.upgrades?.Pointer==visible.Pointer)
            shop.upgrades=original;
        original=visible=null;
    }
    static void Fail(Exception e){
        if(failed)return;
        failed=true;plugin.Log.LogError(e);
        Restore();
        for(int i=0;i<filters.Length;i++)if(filters[i])filters[i].gameObject.SetActive(false);
    }
    static void Opening(Shop __instance){
        try{
            Restore();
            if(!Same(__instance)){
                Array.Clear(filters,0,filters.Length);
                Array.Clear(texts,0,texts.Length);
            }
            shop=__instance;mask=state=0;wait=3;busy=false;next=0;
            for(int i=0;i<filters.Length;i++)if(filters[i])filters[i].SetIsOnWithoutNotify(false);
        }catch(Exception e){Fail(e);}
    }
    static void Before(Shop __instance){
        try{if(!failed&&Same(__instance))Restore();}catch(Exception e){Fail(e);}
    }
    static void After(Shop __instance){
        if(failed||!Same(__instance))return;
        try{
            if(shop.OnlyShowUnBuy.isOn&&state!=0){
                state=0;filters[6].SetIsOnWithoutNotify(false);filters[7].SetIsOnWithoutNotify(false);
            }
            Apply();
        }catch(Exception e){Fail(e);}
    }
    static int Snapshot(Stock list){
        var owned=Common.Global.upgrade;
        int hash=17;
        for(int i=0,n=list.Count;i<n;i++){
            int id=list[i].id;
            int value=owned.ContainsKey(id)?owned[id]:-1;
            hash=unchecked(hash*31+id*7+value);
        }
        return hash;
    }
    static void Apply(){
        if((mask==0&&state==0)||shop.upgrades==null)return;
        var list=shop.upgrades;
        var output=new Stock();
        var owned=Common.Global.upgrade;
        for(int i=0,n=list.Count;i<n;i++){
            var item=list[i];
            bool has=owned.ContainsKey(item.id);
            if(Match(item.id,mask,state,has,has?owned[item.id]:0))output.Add(item);
        }
        original=list;visible=output;
        signature=state!=0?Snapshot(list):0;
        shop.upgrades=output;
        var scroll=shop.ItemScrollRect;
        scroll.StopMovement();
        scroll.OnDataSourceChanged();
        scroll.verticalNormalizedPosition=1f;
        plugin.Log.LogInfo($"Filters {mask}/{state}  {output.Count}/{list.Count}");
    }
    static void Changed(int index,bool on){
        if(failed||busy||!shop||!shop.isActiveAndEnabled)return;
        try{
            busy=true;
            if(index<6)mask=on?mask|(1<<index):mask&~(1<<index);
            else{
                state=on?index-5:0;
                if(on){
                    filters[13-index].SetIsOnWithoutNotify(false);
                    shop.OnlyShowUnBuy.SetIsOnWithoutNotify(false);
                }
            }
            shop.RefreshItemContainer(true);
        }catch(Exception e){Fail(e);}
        finally{busy=false;}
    }
    static void Build(){
        var buy=shop.OnlyShowBuy;
        var unbuy=shop.OnlyShowUnBuy;
        var a=buy.GetComponent<RectTransform>();
        var b=unbuy.GetComponent<RectTransform>();
        var foot=a.parent.GetComponent<RectTransform>();
        var staging=new GameObject("FateFilterSetup");
        staging.SetActive(false);
        try{
            for(int i=0;i<filters.Length;i++){
                int index=i;
                var clone=Obj.Instantiate(buy.gameObject,staging.transform,false);
                clone.name="FateFilter"+i;
                var toggle=filters[i]=clone.GetComponent<Toggle>();
                toggle.onValueChanged=new Toggle.ToggleEvent();
                toggle.group=null;
                toggle.SetIsOnWithoutNotify(false);
                var text=texts[i]=clone.GetComponentInChildren<TMP_Text>(true);
                var localization=text.GetComponent<TextTranslate>();
                if(localization)localization.enabled=false;
                text.text=names[i];
                var ignore=clone.GetComponent<LayoutElement>();
                if(!ignore)ignore=clone.AddComponent<LayoutElement>();
                ignore.ignoreLayout=true;
                var rect=clone.GetComponent<RectTransform>();
                rect.SetParent(foot,false);
                rect.anchorMin=rect.anchorMax=rect.pivot=new Vector2(.5f,.5f);
                rect.sizeDelta=a.rect.size;
                float pitch=b.localPosition.x-a.localPosition.x;
                int col=i<6?i%3:i-5;
                rect.anchoredPosition=new Vector2(a.localPosition.x+(col-1)*pitch,
                    (3-i/3)*a.rect.height);
                toggle.onValueChanged.AddListener((UnityEngine.Events.UnityAction<bool>)(Action<bool>)(v=>Changed(index,v)));
                clone.SetActive(true);
            }
        }finally{Obj.Destroy(staging);}
        plugin.Log.LogInfo($"Shop {shop.Count}  foot {foot.rect.width}x{foot.rect.height}  x {a.localPosition.x} {b.localPosition.x}  size {a.rect.width}x{a.rect.height}  font {texts[0].fontSize}");
    }
    internal static void Tick(){
        if(failed||!shop||!shop.isActiveAndEnabled)return;
        try{
            if(wait>0){wait--;return;}
            if(!shop.OnlyShowBuy||!shop.OnlyShowUnBuy||!shop.OnlyShowBuy.gameObject.activeInHierarchy)return;
            if(!filters[0])Build();
            if(Time.unscaledTime<next)return;
            next=Time.unscaledTime+.18f;
            if(!busy&&state!=0&&original!=null&&Snapshot(original)!=signature)
                shop.RefreshItemContainer(true);
        }catch(Exception e){Fail(e);}
    }
}
public sealed class FateFilterClock:MonoBehaviour {
    public FateFilterClock(IntPtr ptr):base(ptr){}
    public void LateUpdate()=>FateFilters.Tick();
}

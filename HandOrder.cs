// Copyright (C) 2026 xclqnsss
// SPDX-License-Identifier: GPL-3.0-only
extern alias gameplay;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Il2CppInterop.Runtime;
using G = gameplay::GameController;
using Bags = gameplay::HandBagPanelController;
using Controller = gameplay::CardController;
using Seat = gameplay::CardSlotController;
using Cards = Il2CppSystem.Collections.Generic.List<Card>;
using Validator = Il2CppSystem.Func<Card,bool>;

[BepInPlugin("local.sultan.handorder","Hand Order","1.4.0")]
public sealed class HandOrder : BasePlugin {
    static HandOrder self;
    static readonly Dictionary<IntPtr,int> order = new();
    static IntPtr player;
    static int round, first, next, page;
    static bool warned,deferred;
    const int FreshBag=1; // zero-based
    static readonly HashSet<IntPtr> qualified=new();
    static readonly Dictionary<IntPtr,int> slotScores=new();
    static int filterFrame=-1;
    static readonly string cache = Path.Combine(Paths.ConfigPath,"HandOrder.last");

    public override void Load(){
        self=this;
        var h=new Harmony("local.sultan.handorder");
        void Hook(Type type,string method,string callback,bool post=false){
            var patch=new HarmonyMethod(typeof(HandOrder),callback);
            h.Patch(AccessTools.Method(type,method),prefix:post?null:patch,postfix:post?patch:null);
        }
        Hook(typeof(G),"UpdateHandCards",nameof(Prepare));
        Hook(typeof(G),"UpdateHandCards",nameof(RefreshGear),true);
        Hook(typeof(G),"UpdateHandCardPos",nameof(Prepare));
        Hook(typeof(Bags),"Show",nameof(Prepare));
        Hook(typeof(CardExtensions),"IsCurrentHandCard",nameof(Visible),true);
        Hook(typeof(Bags),"AddCardInBag",nameof(Place));
        Hook(typeof(CardExtensions),"CompareBagPos",nameof(Compare),true);
        // The native filter reads Card.bag directly and uses a separate hand query.
        // Keep both in sync with our display-only page, without editing saved cards.
        Hook(typeof(PlayerExtensions),"GetCurrentHandCards",nameof(FilterHand),true);
        // The native hand filter ends when the player seats a card. Equipment
        // suggestions have a longer lifetime, scoped to the open event.
        Hook(typeof(G),"ClearQualifiedBags",nameof(ClearQualification));
        Hook(typeof(G),"ResetHandCardScale",nameof(ClearQualification));
        Hook(typeof(Seat),"DropCard",nameof(Placed),true);
        Hook(typeof(G),"ShowCardInfo",nameof(InspectPerson),true);
        Hook(typeof(gameplay::RitePanelShowController),"OnClose",nameof(ClearFocus));
        h.Patch(AccessTools.Method(typeof(G),"HandCardSortByCondition"),
            prefix:new HarmonyMethod(typeof(HandOrder),nameof(FilterClick)),
            postfix:new HarmonyMethod(typeof(HandOrder),nameof(AfterFilter)));
        Hook(typeof(Controller),"CardMoveUp",nameof(Raise),true);
        // Optional bridge for the daily panel's page navigation. Both plugins
        // continue to work independently; callers never need a HandOrder reference.
        AppDomain.CurrentDomain.SetData("local.sultan.handorder.displayBag",new Func<Card,int>(DisplayBag));
        AppDomain.CurrentDomain.SetData("local.sultan.handorder.gearSlot",new Func<Rite,int>(FocusedSeat));
        AddComponent<HandClock>();
        Log.LogInfo("Hand ordering ready: bag 2, slot highlights x2, per-slot order, equipment hints, encyclopedia pages");
    }

    static void Report(Exception ex){
        if(warned)return;
        warned=true;self.Log.LogWarning(ex);
    }

    // The game assigns uid = card_uid_index++ when creating an instance.
    // A layout rebuild, a drag or a returned card keeps the original uid.
    internal static int Rank(bool fresh,string type,int id,bool equipment){
        if(fresh)return 0;
        if(id==2000558)return 1; // 罪证
        if(id==2000083)return 2; // 妻子的不满
        if(type=="sudan")return 3;
        if(id==2000029)return 4;
        if(type=="char")return 5;
        return equipment?6:7;
    }
    internal static int Page(bool fresh,int home)=>fresh?FreshBag:home;
    internal static bool Fresh(int uid,int begin,int end)=>uid>=begin&&uid<end;
    internal static int Boundary(int previousRound,int currentRound,int begin,int previousNext){
        return currentRound==previousRound?begin:previousNext;
    }
    // OnClose also calls UpdateHandCardPos and IsCurrentHandCard while it
    // returns reward cards. Let the native bag own those cards until it finishes.
    static bool Defer(G g){
        if(!g||!g.riteSettling&&(!g.riteResultPanel||!g.riteResultPanel.isActiveAndEnabled))return false;
        if(!deferred){order.Clear();ClearFocus();deferred=true;}
        return true;
    }
    static int preparedFrame=-1, preparedCount=-1;
    static void Prepare(){
        try{
            if(Defer(G.Inst))return;
            var p=Common.Player;
            if(p==null||p.cards==null){order.Clear();ClearFocus();player=IntPtr.Zero;return;}
            var cards=p.cards;
            int now=p.round, limit=p.card_uid_index, bag=p.BagIndex;
            int frame=UnityEngine.Time.frameCount, count=cards.Count;
            bool reset=p.Pointer!=player||now<round||limit<next||now>round+1;
            bool changed=reset||now!=round||limit!=next;
            // Several layout hooks can run in the same frame for one click.
            if(!deferred&&!changed&&page==bag&&preparedFrame==frame&&preparedCount==count)return;
            deferred=false;
            preparedFrame=-1;
            if(reset||now!=round)ClearFocus();
            else if(page!=bag&&filterFrame<0){qualified.Clear();slotScores.Clear();HideMarks();}
            string key=null;
            if(changed){
                var snapshot=new List<string>();
                for(int i=0;i<count;i++){
                    var c=cards[i];if(c!=null)snapshot.Add(c.uid+"."+c.id);
                }
                snapshot.Sort(StringComparer.Ordinal);
                key=p.configId+"|"+now+"|"+limit+"|"+string.Join(",",snapshot);
            }
            if(reset){
                first=limit;
                try{
                    if(File.Exists(cache)){
                        var data=File.ReadAllLines(cache);
                        if(data.Length==2&&data[0]==key&&int.TryParse(data[1],out int saved)&&saved>=0&&saved<=limit)
                            first=saved;
                    }
                }catch(Exception e){Report(e);}
            }else first=Boundary(round,now,first,next);
            player=p.Pointer;round=now;next=limit;page=bag;
            order.Clear();
            for(int i=0;i<count;i++){
                var c=cards[i];if(c==null)continue;
                var data=c.data;if(data==null)continue;
                string kind=data.type;
                bool equip=kind=="item"&&CardExtensions.GetTag(c,"equipment",false)>0;
                order[c.Pointer]=Rank(Fresh(c.uid,first,next),kind,c.id,equip);
            }
            preparedCount=count;preparedFrame=frame;
            if(changed){
                try{File.WriteAllLines(cache,new[]{key,first.ToString()});}
                catch(Exception e){Report(e);}
            }
        }catch(Exception e){order.Clear();Report(e);}
    }
    internal static void Tick(){
        try{
            var g=G.Inst;
            if(!g||!g.isActiveAndEnabled||Common.Player==null){if(gearRite!=IntPtr.Zero)ClearFocus();return;}
            var p=Common.Player;
            if(gearRite!=IntPtr.Zero&&!SameEvent(g))ClearFocus();
            if(gearDirty&&filterFrame<0&&g.CurrentDrag==null)RefreshGear(g);
            if(Defer(g))return;
            if(!deferred&&player==p.Pointer&&round==p.round&&next==p.card_uid_index&&page==p.BagIndex)return;
            if(g.CurrentDrag!=null)return;
            Prepare();
            if(player==p.Pointer)g.NeedUpdateHandCards=true;
        }catch(Exception ex){Report(ex);}
    }
    static bool New(Card c)=>c!=null&&order.TryGetValue(c.Pointer,out var v)&&v==0;
    static void Visible(Card __0,ref bool __result){
        if(!New(__0))return;
        try{
            var p=Common.Player;
            if(!Defer(G.Inst)&&p!=null&&p.Pointer==player&&p.round==round)
                __result=p.BagIndex==FreshBag&&CardExtensions.IsHandCard(__0);
        }catch(Exception e){Report(e);}
    }
    // This is the view's bag parameter. Do not overwrite Card.bag or Card.bagpos.
    static void Place(Card __0,ref int __1){__1=Page(New(__0),__1);}
    static int DisplayBag(Card card)=>Page(New(card),card.bag);
    static void ClearQualification(){qualified.Clear();slotScores.Clear();}
    static void ClearFocus(){
        ClearQualification();gearScore=null;gearRite=IntPtr.Zero;gearDirty=false;HideMarks();
    }
    // Gear is advisory only: never change the native validator, flash, or list of legal bags.
    static readonly List<GameObject> marks=new();
    static Func<Card,int> gearScore;
    static IntPtr gearRite;
    static int gearSlot;
    static bool gearDirty;
    static bool SameEvent(G g)=>g&&g.HasRitePanelShow()&&g.ritePanel&&
        g.ritePanel.Current?.Pointer==gearRite;
    static int FocusedSeat(Rite rite)=>rite!=null&&rite.Pointer==gearRite?gearSlot+1:0;
    static void FocusSeat(Rite rite,int index,Func<Card,int> score){
        gearRite=rite.Pointer;gearSlot=index;gearScore=score;gearDirty=score!=null;
        if(score==null)HideMarks();
    }
    static void RememberPerson(G g,Seat seat){
        var person=seat.Current;
        if(!g||!g.HasRitePanelShow()||!g.ritePanel||!seat.panel||seat.panel.Pointer!=g.ritePanel.Pointer||
           person==null||!CardExtensions.IsChar(person)||!CardExtensions.IsHandCard(person))return;
        var rite=g.ritePanel.Current;
        if(rite==null)return;
        var provider=AppDomain.CurrentDomain.GetData("local.sultan.daily.slotScore") as Func<Rite,int,Func<Card,int>>;
        FocusSeat(rite,seat.Index,provider?.Invoke(rite,seat.Index+1));
    }
    static void Placed(Seat __instance){
        try{if(__instance)RememberPerson(G.Inst,__instance);}catch(Exception ex){Report(ex);}
    }
    static void InspectPerson(G __instance,Card __0){
        try{
            if(__0==null||!__instance.HasRitePanelShow()||!__instance.ritePanel)return;
            var slots=__instance.ritePanel.Slots;
            for(int i=0;slots!=null&&i<slots.Count;i++){
                var seat=slots[i];
                if(seat&&seat.Current?.uid==__0.uid){RememberPerson(__instance,seat);return;}
            }
        }catch(Exception ex){Report(ex);}
    }
    static void HideMarks(){
        foreach(var mark in marks)if(mark)mark.SetActive(false);
        marks.Clear();
    }
    static RectTransform Overlay(Transform parent,string name,Vector2 min,Vector2 max){
        var go=new GameObject(name,new Il2CppSystem.Type[]{Il2CppType.Of<RectTransform>()});
        var rt=go.GetComponent<RectTransform>();
        rt.SetParent(parent,false);rt.anchorMin=min;rt.anchorMax=max;
        rt.offsetMin=rt.offsetMax=Vector2.zero;
        return rt;
    }
    static void MarkGear(Controller cc,int points){
        var render=cc.cardRender;
        if(!render||!render.text)return;
        var parent=render.transform;
        const string marker="StewardGearBonus";
        var mark=parent.Find(marker);
        if(!mark){
            var glow=Overlay(parent,marker,new Vector2(.03f,.03f),new Vector2(.97f,.97f));
            glow.gameObject.SetActive(false);
            var wash=glow.gameObject.AddComponent<Image>();
            wash.raycastTarget=false;wash.color=new Color(.12f,.92f,.78f,.16f);
            var chip=Overlay(glow,"Bonus",new Vector2(0,.80f),new Vector2(.49f,1));
            var bg=chip.gameObject.AddComponent<Image>();
            bg.raycastTarget=false;bg.color=new Color(.025f,.25f,.22f,.97f);
            var text=Overlay(chip,"Value",Vector2.zero,Vector2.one).gameObject.AddComponent<TMPro.TextMeshProUGUI>();
            text.font=render.text.font;text.alignment=TMPro.TextAlignmentOptions.Center;
            text.enableAutoSizing=true;text.fontSizeMin=5;text.fontSizeMax=36;
            text.color=new Color(.64f,1f,.88f);text.raycastTarget=false;
            mark=glow;
        }
        var label=mark.Find("Bonus/Value").GetComponent<TMPro.TextMeshProUGUI>();
        label.text="+"+points;
        marks.Add(mark.gameObject);
        mark.gameObject.SetActive(true);
    }
    static void RefreshGear(G __instance){
        if(gearScore==null||filterFrame>=0)return;
        gearDirty=false;
        try{
            HideMarks();
            var p=Common.Player;
            if(p==null||p.Pointer!=player||!SameEvent(__instance)||Defer(__instance))return;
            var cards=p.cards;
            int bag=p.BagIndex;
            for(int i=0,n=cards.Count;i<n;i++){
                var card=cards[i];
                if(card==null||DisplayBag(card)!=bag||!card.gameObject||!CardExtensions.IsHandCard(card)||
                   CardExtensions.GetTag(card,"equipment",false)<=0)continue;
                var cc=gameplay::CardExtensions.SafeGetController(card);
                if(!cc||cc.slot!=null||(cc.cardFlashController&&cc.cardFlashController.flash))continue;
                int points=gearScore(card);
                if(points>0)MarkGear(cc,points);
            }
        }catch(Exception e){gearScore=null;HideMarks();Report(e);}
    }
    // Resolve the clicked slot once. The native filter calls CompareBagPos before
    // the flashes are displayed, so its comparison needs scores in the prefix.
    static Func<Card,int> ClickScore(G g){
        if(g.CurrentSlot<0||!g.HasRitePanelShow()||!g.ritePanel)return null;
        var rite=g.ritePanel.Current;
        if(rite==null)return null;
        var provider=AppDomain.CurrentDomain.GetData("local.sultan.daily.slotScore") as Func<Rite,int,Func<Card,int>>;
        return provider?.Invoke(rite,g.CurrentSlot+1);
    }

    // The book accepts ordinary objects, including ones that only produce a refusal.
    // Each entry below identifies the game's actual page-producing settlement.
    static int Chapter(int id,bool sudan)=>sudan?3:id switch {
        2000693=>1, 2000668 or 2000960 or 2000961=>2,
        2000281 or 2001169 or 2001147=>4, 2000844 or 2000848=>5,
        2001182=>6, 2000556=>7, 2000778=>8, 2000461=>9, 2001218=>10,
        2000982=>11, _=>0
    };
    static readonly string[] pageRules={
        "",
        "d0269040-8566-4244-8a35-43deae6c95f4",
        "c30ec4f2-313f-4924-8cc3-a00fc5223d31",
        "8710ecea-68e6-4c17-b3af-e8fe3eade404",
        "e7ba1015-595f-40b3-b01d-39c263d63a0c",
        "84268039-e6f9-44ed-b916-ef6cb934d8c9",
        "1ab76276-effc-4056-9bd8-abe2d42b2a4f",
        "b3028ba5-ca9d-4116-b88d-d1ca273ccf70",
        "cd588007-ce1b-41da-80df-0d715cc41d30",
        "d02803c9-0c12-4317-9512-19f667c5b390",
        "13cae247-2cb9-47ec-905a-c27ae57e2e55",
        "e6a170fc-12b1-4a34-8726-276fbe3d7bf1"
    };
    static Validator BookFilter(G g,Validator original){
        if(original==null||g.CurrentSlot!=12||!g.HasRitePanelShow()||!g.ritePanel)return original;
        var rite=g.ritePanel.Current;
        if(rite==null||rite.id!=5006718||rite.start||Common.Player==null)return original;
        var rules=new ICondition[pageRules.Length];
        var results=rite.data?.settlement;
        if(results==null)return original;
        for(int i=0;i<results.Length;i++){
            var part=results[i];
            int page=part==null?-1:Array.IndexOf(pageRules,part.guid);
            if(page>0)rules[page]=part.condition;
        }
        // If a game update replaces the rules, preserve the original interaction.
        for(int i=1;i<rules.Length;i++)if(rules[i]==null)return original;
        var saved=rite.cards;
        var slots=new Cards();
        for(int i=0;i<13;i++)slots.Add(saved!=null&&i<saved.Count?saved[i]:null);
        var shown=g.ritePanel.Slots;
        for(int i=0;shown!=null&&i<shown.Count;i++){
            var slot=shown[i];
            if(slot&&slot.Index>=0&&slot.Index<12&&slot.Current!=null)slots[slot.Index]=slot.Current;
        }
        // Preview slot 13 on a detached rite. Only predicates run, never actions.
        var preview=new Rite{id=rite.id,uid=rite.uid,data=rite.data,cards=slots};
        var hand=PlayerExtensions.GetHandCards(Common.Player);
        if(hand==null)return original;
        var allowed=new HashSet<IntPtr>();
        for(int i=0,n=hand.Count;i<n;i++){
            var card=hand[i];if(card==null)continue;
            int page=Chapter(card.id,card.data?.type=="sudan");
            if(page==0||slots[page-1]!=null||!original.Invoke(card))continue;
            slots[12]=card;
            var ctx=new ConditionContext(preview,null,null,card,false,false);
            if(rules[page].IsSatisfied(ctx))allowed.Add(card.Pointer);
        }
        return (Validator)(Func<Card,bool>)(card=>card!=null&&allowed.Contains(card.Pointer));
    }
    // Replace only the display predicate, not the slot's validation or DropCard.
    static void FilterClick(G __instance,ref Validator __0){
        try{if(!Defer(__instance))__0=BookFilter(__instance,__0);}
        catch(Exception ex){Report(ex);}
        BeforeFilter(__instance,__0);
    }

    // The game increments its page cursor before showing a non-empty list.
    // On the first click start at the current page if it has matches.
    static void BeforeFilter(G __instance,Validator __0){
        filterFrame=-1;
        ClearQualification();
        try{
            var p=Common.Player;
            if(p==null||__0==null||Defer(__instance))return;
            Prepare();
            if(player!=p.Pointer)return;
            Func<Card,int> score=null;
            try{score=ClickScore(__instance);}catch(Exception e){Report(e);}
            bool fresh=first<next;
            if(!fresh&&score==null)return;
            var hand=PlayerExtensions.GetHandCards(p);
            var pages=__instance.qualified_bags_has_cards;
            if(hand==null||pages==null)return;
            var matches=new SortedSet<int>();
            for(int i=0,n=hand.Count;i<n;i++){
                var card=hand[i];
                if(card==null)continue;
                if(!fresh){
                    if(CardExtensions.IsChar(card)&&__0.Invoke(card))slotScores[card.Pointer]=score(card);
                    continue;
                }
                if(!__0.Invoke(card))continue;
                if(score!=null&&CardExtensions.IsChar(card))slotScores[card.Pointer]=score(card);
                int target=DisplayBag(card);
                if(target>=0&&target<=3)matches.Add(target);
            }
            filterFrame=UnityEngine.Time.frameCount;
            if(score!=null&&slotScores.Count>0){
                FocusSeat(__instance.ritePanel.Current,__instance.CurrentSlot,score);
            }
            if(!fresh)return;
            bool same=pages.Count==matches.Count;
            int j=0;
            foreach(int bag in matches)if(same&&pages[j++]!=bag)same=false;
            if(!same){
                pages.Clear();
                foreach(int bag in matches)pages.Add(bag);
                __instance.qualified_bags_index=Math.Max(0,pages.IndexOf(p.BagIndex))-1;
            }
        }catch(Exception ex){filterFrame=-1;ClearFocus();Report(ex);}
    }
    // GetCurrentHandCards returns a fresh FindAll list. Only project that list
    // during the native synchronous click, never the player's inventory.
    static void FilterHand(Player __0,Cards __result){
        try{
            if(first>=next||filterFrame<0||filterFrame!=UnityEngine.Time.frameCount)return;
            if(__0==null||__0.Pointer!=player||__result==null||__result.Pointer==__0.cards.Pointer)return;
            if(__0.BagIndex!=FreshBag){
                for(int i=__result.Count-1;i>=0;i--)if(New(__result[i]))__result.RemoveAt(i);
                return;
            }
            var all=__0.cards;
            for(int i=0,n=all.Count;i<n;i++){
                var c=all[i];
                if(New(c)&&c.bag!=FreshBag&&CardExtensions.IsHandCard(c)&&c.gameObject)
                    __result.Add(c);
            }
        }catch(Exception ex){Report(ex);}
    }
    static void AfterFilter(G __instance){
        filterFrame=-1;
        try{
            var p=Common.Player;
            if(p==null||p.Pointer!=player||Defer(__instance)){ClearFocus();return;}
            var cards=p.cards;
            int visible=p.BagIndex;
            for(int i=0,n=cards.Count;i<n;i++){
                var c=cards[i];
                if(c==null||DisplayBag(c)!=visible||!CardExtensions.IsHandCard(c)||!c.gameObject)continue;
                var cc=gameplay::CardExtensions.SafeGetController(c);
                if(!cc||cc.slot!=null||!cc.cardFlashController||!cc.cardFlashController.flash)continue;
                qualified.Add(c.Pointer);
                // Double the native +10% emphasis only. Native reset restores 1.
                var tr=cc.cardFlashController.transform;
                var scale=tr.localScale;
                if(Math.Abs(scale.y-1.10f)<.001f)tr.localScale=UnityEngine.Vector3.one*1.20f;
            }
        }catch(Exception ex){Report(ex);}
        finally{
            // Only the cards actually highlighted on the visible page stay promoted.
            foreach(var id in slotScores.Keys.Where(id=>!qualified.Contains(id)).ToArray())slotScores.Remove(id);
            RefreshGear(__instance);
        }
    }
    static void Raise(Controller __instance){
        try{
            if(!__instance||!__instance.isMoveUp||__instance.slot!=null||!__instance.rect||
                __instance.card==null||!CardExtensions.IsCurrentHandCard(__instance.card))return;
            var rect=__instance.rect;
            var size=rect.sizeDelta;
            float baseline=__instance.oldSize.y;
            // The original uses oldSize + 100. Do not accumulate on repeat hover.
            if(Math.Abs(size.y-baseline-100f)<.01f){
                size.y=baseline+200f;
                rect.sizeDelta=size;
            }
        }catch(Exception ex){Report(ex);}
    }
    static void Compare(Card __0,Card __1,ref int __result){
        if(__0==null||__1==null)return;
        if(!order.TryGetValue(__0.Pointer,out int a)||!order.TryGetValue(__1.Pointer,out int b))return;
        bool aScored=slotScores.TryGetValue(__0.Pointer,out int sa);
        bool bScored=slotScores.TryGetValue(__1.Pointer,out int sb);
        if(aScored!=bScored){__result=aScored?-1:1;return;}
        if(aScored&&sa!=sb){__result=sb.CompareTo(sa);return;}
        int focus=qualified.Contains(__1.Pointer).CompareTo(qualified.Contains(__0.Pointer));
        if(focus!=0)__result=focus;
        else if(a!=b)__result=a.CompareTo(b);
        else if(a==0)__result=__1.uid.CompareTo(__0.uid);
        // Within older groups, retain the game's own comparison.
    }
}

public sealed class HandClock : UnityEngine.MonoBehaviour {
    public HandClock(IntPtr ptr):base(ptr){}
    public void Update()=>HandOrder.Tick();
}

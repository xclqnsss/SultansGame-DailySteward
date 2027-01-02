// Copyright (C) 2026 xclqnsss
// SPDX-License-Identifier: GPL-3.0-only
extern alias gameplay;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Il2CppInterop.Runtime;
using G = gameplay::GameController;
using Bags = gameplay::HandBagPanelController;
using Controller = gameplay::CardController;
using Wizard = gameplay::WizardController;
using Seat = gameplay::CardSlotController;
using Pointer = UnityEngine.EventSystems.PointerEventData;
using Cards = Il2CppSystem.Collections.Generic.List<Card>;
using Validator = Il2CppSystem.Func<Card,bool>;

[BepInPlugin("local.sultan.handorder","Hand Order","1.5.12")]
public sealed class HandOrder : BasePlugin {
    static HandOrder self;
    static readonly Dictionary<IntPtr,int> order = new();
    static readonly Dictionary<IntPtr,int> gearGains=new();
    static readonly Dictionary<IntPtr,int> itemGains=new();
    static readonly Dictionary<int,Dictionary<IntPtr,int>> itemBySlot=new();
    static readonly List<Card> looseItems=new();
    static int itemFocus=-1;
    static IntPtr gearBoard;
    static bool gearReorder;
    static readonly Dictionary<IntPtr,int> siegeFirst=new();
    static int siege;
    static bool siegeChanged;
    static IntPtr player;
    static int round, first, next, page;
    static bool warned,deferred;
    static int firstLayoutFrame=-1;
    static readonly List<Card> recent=new();
    static bool badgesDirty;
    static readonly HashSet<IntPtr> qualified=new();
    static readonly Dictionary<IntPtr,int> slotScores=new();
    static int filterFrame=-1;
    static int searchedSlot=-1;
    static IntPtr searchedRite;
    static IntPtr fusionRite;
    static int fusionIndex=-1;
    static bool fusionDirty;
    static readonly List<(Controller view,IntPtr card)> fusionViews=new();
    // Splitting any stack is not receiving another reward. Uids are
    // scoped to the current save/round and never written into the game save.
    static readonly HashSet<int> splitUids=new();
    static bool splitChanged;
    // A drawn Sultan card can have been created at the start of the run.
    // Preserve its actual position between rewards issued before and after it.
    static readonly Dictionary<int,long> draws=new();
    static IntPtr drawOwner;
    static int drawDay;
    static bool drawChanged;
    static Wizard reveal;
    static IntPtr revealOwner,revealCard;
    static int revealDay,revealLimit;
    static bool revealRefresh;
    static readonly string cache = Path.Combine(Paths.ConfigPath,"HandOrder.last");

    public override void Load(){
        self=this;
        var h=new Harmony("local.sultan.handorder");
        void Hook(Type type,string method,string callback,bool post=false){
            var patch=new HarmonyMethod(typeof(HandOrder),callback);
            h.Patch(AccessTools.Method(type,method),prefix:post?null:patch,postfix:post?patch:null);
        }
        Hook(typeof(G),"UpdateHandCards",nameof(Prepare));
        Hook(typeof(G),"UpdateHandCards",nameof(HandRedrawn),true);
        Hook(typeof(G),"UpdateHandCardPos",nameof(Prepare));
        Hook(typeof(Bags),"Show",nameof(Prepare));
        // Native GenCard / GenSudanCard give a card to the player here.
        // The wizard temporarily borrows the actual hand object for the flip.
        // Install the release hook first, so a partial install cannot hold the hand.
        try{
            Hook(typeof(Wizard),"OnEndDrawSudan",nameof(EndReveal),true);
            Hook(typeof(Wizard),"OnBeginDrawSudan",nameof(BeginReveal));
        }catch(Exception e){Log.LogWarning("Sultan reveal tracking unavailable: "+e.Message);}
        Hook(typeof(G),"PutCardOnTable",nameof(Receiving));
        // Rendering and navigation never change a card's destination.
        Hook(typeof(Bags),"AddCardInBag",nameof(BagCardDrawn),true);
        Hook(typeof(Bags),"Hide",nameof(ClearBagViews),true);
        Hook(typeof(Bags),"UpdateCardPos",nameof(QueueBadges),true);
        Hook(typeof(G),"InitBagGroup",nameof(QueueBadges),true);
        Hook(typeof(Controller),"Init",nameof(QueueBadges),true);
        Hook(typeof(Controller),"OnEndDrag",nameof(QueueBadges),true);
        Hook(typeof(Controller),"RemoveFromSlot",nameof(SeatChanged),true);
        Hook(typeof(CardExtensions),"CompareBagPos",nameof(Compare),true);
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
        try{
            h.Patch(AccessTools.Method(typeof(Controller),"CardSplit",new[]{typeof(int)}),
                prefix:new HarmonyMethod(typeof(HandOrder),nameof(BeforeSplit)),
                postfix:new HarmonyMethod(typeof(HandOrder),nameof(AfterSplit)));
        }catch(Exception e){Log.LogWarning("Stack split tracking unavailable: "+e.Message);}
        try{
            Hook(typeof(Controller),"OnBeginDrag",nameof(BeginCarry));
            Hook(typeof(Controller),"OnPointerDown",nameof(GearPress));
            Hook(typeof(Controller),"OnPointerUp",nameof(GearRelease));
        }catch(Exception e){Log.LogWarning("Unequip lock gesture unavailable: "+e.Message);}
        try{Hook(typeof(Controller),"CardResetMove",nameof(ResetGrip),true);}
        catch(Exception e){Log.LogWarning("Raised card reset hook unavailable: "+e.Message);}
        AppDomain.CurrentDomain.SetData("local.sultan.handorder.gearSlot",new Func<Rite,int>(FocusedSeat));
        AppDomain.CurrentDomain.SetData("local.sultan.handorder.lockChanged",new Action<Card>(LockChanged));
        AddComponent<HandClock>();
        Log.LogInfo("Hand ordering ready: gold, forged gold, useful gear and roll items in native bags, new cards with diamonds, per-bag counts, slot highlights x2, double-click unequip lock, encyclopedia pages");
    }

    static void Report(Exception ex){
        if(warned)return;
        warned=true;self.Log.LogWarning(ex);
    }

    // Rank only within native bags. Gold includes re-issued change, never a new card.
    internal static int Rank(bool fresh,string type,int id,bool equipment){
        if(id==2000029)return -2;
        if(id==2001190)return -1; // 造币. Display priority only.
        if(fresh)return 0;
        if(type=="char")return 5;
        if(id==2000558)return 1; // 罪证
        if(id==2000083)return 2; // 妻子的不满
        if(type=="sudan")return 3;
        return equipment?6:7;
    }
    internal static bool Fresh(int uid,int begin,int end)=>uid>=begin&&uid<end;
    internal static int Boundary(int previousRound,int currentRound,int begin,int previousNext){
        return currentRound==previousRound?begin:previousNext;
    }
    // Exclude only newly allocated halves. The original stack keeps its own
    // status, and a separate reward with the same template id still counts.
    static void BeforeSplit(Controller __instance,out int __state){
        __state=-1;
        try{
            var p=Common.Player;
            var c=__instance?__instance.card:null;
            if(c==null||c.id==2000029||p==null||p.Pointer!=player||p.round!=round)return;
            __state=p.card_uid_index;
        }catch(Exception e){Report(e);}
    }
    static void AfterSplit(Controller __instance,Card __result,int __state){
        if(__state<0||__result==null)return;
        try{
            var p=Common.Player;
            if(p==null||p.Pointer!=player||p.round!=round)return;
            int limit=p.card_uid_index;
            void Keep(Card c){
                if(c==null||c.id!=__result.id||!Fresh(c.uid,__state,limit)||!splitUids.Add(c.uid))return;
                // The native split may already have triggered a layout pass.
                order.Remove(c.Pointer);
                splitChanged=true;
            }
            Keep(__result);
            if(__instance)Keep(__instance.card);
        }catch(Exception e){Report(e);}
    }
    static void DrawContext(Player p){
        if(drawOwner==p.Pointer&&drawDay==p.round)return;
        draws.Clear();drawChanged=false;
        drawOwner=p.Pointer;drawDay=p.round;
    }
    static long Issued(int uid)=>draws.TryGetValue(uid,out var stamp)?stamp:(long)uid<<32;
    // GenSudanCard creates a view only in the current bag. The wizard then moves
    // that view into its holder and clears NeedUpdateHandCards. A layout request
    // before OnEndDrawSudan would reparent the view back into the hand.
    static void BeginReveal(Wizard __instance){
        try{
            var p=Common.Player;
            revealCard=IntPtr.Zero;
            revealOwner=p?.Pointer??IntPtr.Zero;
            revealDay=p?.round??-1;
            reveal=p==null?null:__instance;
        }catch(Exception e){reveal=null;Report(e);}
    }
    static bool SameReveal(Player p)=>p!=null&&p.Pointer==revealOwner&&p.round==revealDay;
    static void EndReveal(Wizard __instance){
        try{
            if(!ReferenceEquals(reveal,null)&&reveal.Pointer==__instance.Pointer)
                ReleaseReveal(Common.Player);
        }catch(Exception e){reveal=null;Report(e);}
    }
    static void ReleaseReveal(Player p){
        var pending=revealCard;
        reveal=null;revealCard=IntPtr.Zero;
        if(pending==IntPtr.Zero||!SameReveal(p))return;
        // A redraw can return a card to the deck. Only finish the exact card
        // still owned by this player, and keep its original receipt order.
        var cards=p.cards;
        for(int i=0;cards!=null&&i<cards.Count;i++){
            var c=cards[i];
            if(c?.Pointer!=pending)continue;
            if(c.data?.type=="sudan"&&CardExtensions.IsHandCard(c))
                AcceptDraw(G.Inst,p,c,revealLimit,true);
            break;
        }
    }
    static void AcceptDraw(G game,Player p,Card c,int limit,bool fromReveal=false){
        DrawContext(p);
        // Only an actual new flip can reissue a card returned to the deck.
        // Rendering an existing card must still preserve manual bag changes.
        if(!fromReveal&&draws.ContainsKey(c.uid))return;
        long stamp=(((long)limit-1)<<32)+1;
        foreach(long prior in draws.Values)if(prior>=stamp)stamp=prior+1;
        draws[c.uid]=stamp;
        drawChanged=true;
        if(fromReveal)revealRefresh=true;
        Classify(game,c);
    }
    static void Receiving(G __instance,Card __0){
        try{
            var p=Common.Player;var c=__0;
            if(!__instance||p==null||c==null||c.id==2000029||!CardExtensions.IsHandCard(c))return;
            int uid=c.uid,limit=p.card_uid_index;
            if(c.data?.type=="sudan"){
                if(!ReferenceEquals(reveal,null)&&SameReveal(p)&&revealCard==IntPtr.Zero){
                    revealCard=c.Pointer;
                    revealLimit=limit;
                }else if(c.Pointer!=revealCard)AcceptDraw(__instance,p,c,limit);
                return;
            }
            if(p.Pointer!=player||p.round<round||p.round>round+1||
               !Fresh(uid,p.round==round?first:next,limit)||splitUids.Contains(uid))return;
            Classify(__instance,c);
        }catch(Exception e){Report(e);}
    }
    static void Classify(G game,Card c){
        if(!game||Common.Global==null||!Common.Global.isAutoClassify)return;
        int bag=game.AutoClassifyGetBagIndex(c);
        if((uint)bag<4&&c.bag!=bag)c.bag=bag;
    }
    // Let the native settlement finish putting rewards into their bags.
    static bool Defer(G g){
        if(!g||!g.riteSettling&&(!g.riteResultPanel||!g.riteResultPanel.isActiveAndEnabled))return false;
        if(!deferred){order.Clear();ClearFresh();ClearFocus();deferred=true;}
        return true;
    }
    // Ordering is visual, scoped to the three siege boards and to each bag.
    // Do not reuse the fresh-card rank: the diamond and counts must not change.
    static int OpenSiege(G g){
        if(!g||!g.HasRitePanelShow()||!g.ritePanel)return 0;
        var rite=g.ritePanel.Current;
        return rite!=null&&(rite.id is 5010011 or 5010012 or 5010013)&&!rite.start&&!rite.IsCleaned?rite.id:0;
    }
    static int SiegePriority(int task,int id)=>id switch {
        2000477=>5, // 天命所归
        2000888 when task is 5010011 or 5010012=>4, // 阿里木的手下
        2000385=>3, // 大炸弹
        2000428 or 2000429 or 2000430 or 2000431=>2, // 龙卷风
        2000780 when task is 5010012 or 5010013=>1, // 蓝巾军
        _=>0
    };
    static int preparedFrame=-1, preparedCount=-1;
    static void Prepare(){
        try{
            if(!ReferenceEquals(reveal,null)||Defer(G.Inst))return;
            var p=Common.Player;
            if(p==null||p.cards==null){order.Clear();ClearFresh();ClearFocus();player=IntPtr.Zero;return;}
            var cards=p.cards;
            int now=p.round, limit=p.card_uid_index, bag=p.BagIndex;
            int frame=UnityEngine.Time.frameCount, count=cards.Count;
            bool reset=p.Pointer!=player||now<round||limit<next||now>round+1;
            DrawContext(p);
            bool changed=reset||now!=round||limit!=next||splitChanged||drawChanged||
                (first<next||draws.Count!=0)&&preparedCount!=count;
            // Several layout hooks can run in the same frame for one click.
            int battle=OpenSiege(G.Inst);
            if(!deferred&&!changed&&page==bag&&preparedFrame==frame&&preparedCount==count&&siege==battle&&
               !gearDirty&&gearBoard==GearBoard(G.Inst))return;
            deferred=false;
            preparedFrame=-1;
            if(reset||now!=round){ClearFresh();ClearFocus();splitUids.Clear();}
            else if(page!=bag&&filterFrame<0){ClearQualification();HideMarks();}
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
                if(!drawChanged)draws.Clear();
                try{
                    if(File.Exists(cache)){
                        var data=File.ReadAllLines(cache);
                        if(data.Length>=2&&data.Length<=4&&data[0]==key&&int.TryParse(data[1],out int saved)&&saved>=0&&saved<=limit){
                            first=saved;
                            if(data.Length>=3)foreach(string token in data[2].Split(','))
                                if(int.TryParse(token,out int uid)&&Fresh(uid,first,limit))splitUids.Add(uid);
                            if(data.Length==4)foreach(string token in data[3].Split(',')){
                                var parts=token.Split(':');
                                if(parts.Length==2&&int.TryParse(parts[0],out int id)&&id>0&&id<limit&&
                                   long.TryParse(parts[1],out long stamp)&&stamp>0&&stamp<((long)limit<<32)&&
                                   !draws.ContainsKey(id))draws.Add(id,stamp);
                            }
                        }
                    }
                }catch(Exception e){Report(e);}
            }else first=Boundary(round,now,first,next);
            player=p.Pointer;round=now;next=limit;page=bag;
            if(siege!=battle){
                if(filterFrame<0)ClearQualification();
                siege=battle;siegeChanged=true;
            }
            siegeFirst.Clear();
            order.Clear();
            recent.Clear();
            equipmentCards.Clear();
            looseItems.Clear();
            bool inRite=GearBoard(G.Inst)!=IntPtr.Zero;
            protectedCards.Clear();
            var locked=LockQuery();
            for(int i=0;i<count;i++){
                var c=cards[i];if(c==null)continue;
                var data=c.data;if(data==null)continue;
                string kind=data.type;
                // A character's worn items do not make the wearer an equipment card.
                bool wearable=kind=="item"?CardExtensions.GetTag(c,"equipment",false)>0:
                    kind=="char"&&CardExtensions.GetTag(data,"equipment")>0;
                if(wearable)equipmentCards.Add(c);
                bool equip=kind=="item"&&wearable;
                int uid=c.uid;
                bool fresh=Fresh(uid,first,next)||kind=="sudan"&&draws.ContainsKey(uid);
                int rank=Rank(fresh&&!splitUids.Contains(uid),kind,c.id,equip);
                order[c.Pointer]=rank;
                if(inRite&&kind=="item"&&!wearable&&rank>=0)looseItems.Add(c);
                if(siege!=0){
                    int priority=SiegePriority(siege,c.id);
                    if(priority>0)siegeFirst[c.Pointer]=priority;
                }
                if(rank==0||rank==-1&&fresh&&!splitUids.Contains(uid))recent.Add(c);
                if(kind=="char"&&locked!=null&&locked(p,c))protectedCards[uid]=c;
            }
            ScoreGear(G.Inst);
            ScoreItems(G.Inst);
            QueueBadges();
            // Native loading can restore saved positions after the first full
            // redraw. Keep one refresh pending until the map accepts input.
            if(reset)firstLayoutFrame=frame;
            preparedCount=count;preparedFrame=frame;splitChanged=drawChanged=false;
            if(changed){
                try{
                    var lines=new List<string>{key,first.ToString()};
                    if(splitUids.Count>0||draws.Count>0)lines.Add(string.Join(",",splitUids.OrderBy(uid=>uid)));
                    if(draws.Count>0)lines.Add(string.Join(",",draws.Select(x=>x.Key+":"+x.Value)));
                    File.WriteAllLines(cache,lines);
                }
                catch(Exception e){Report(e);}
            }
        }catch(Exception e){order.Clear();ClearFresh();Report(e);}
    }
    internal static void Tick(){
        try{
            var g=G.Inst;
            if(!g||!g.isActiveAndEnabled||Common.Player==null){
                reveal=null;revealCard=IntPtr.Zero;revealRefresh=false;
                if(gearRite!=IntPtr.Zero||gearBoard!=IntPtr.Zero)ClearFocus();
                firstLayoutFrame=-1;
                if(player!=IntPtr.Zero){ClearFresh();order.Clear();player=IntPtr.Zero;}
                return;
            }
            var p=Common.Player;
            if(!ReferenceEquals(reveal,null)){
                if(reveal&&reveal.isActiveAndEnabled&&SameReveal(p))return;
                // Closing or disabling the wizard may skip the animation event.
                ReleaseReveal(p);
            }
            if(gearRite!=IntPtr.Zero&&!SameEvent(g))ClearFocus();
            if(Defer(g))return;
            // Keep the pressed controller alive until the game starts dragging.
            if(filterFrame>=0||g.CurrentDrag!=null||pressed.view!=IntPtr.Zero&&Time.unscaledTime-pressed.time<.5f)return;
            // A native position-only pass can consume drawChanged before Tick.
            bool returned=revealRefresh&&SameReveal(p);
            revealRefresh=false;
            bool layout=returned||deferred||splitChanged||drawChanged||siegeChanged||siege!=OpenSiege(g)||
               player!=p.Pointer||round!=p.round||next!=p.card_uid_index||page!=p.BagIndex||
               (badgesDirty&&p.cards!=null&&preparedCount!=p.cards.Count);
            if(layout||gearDirty||gearBoard!=GearBoard(g))Prepare();
            if(layout||gearReorder||firstLayoutFrame>=0){
                bool loading=firstLayoutFrame>=0&&!g.HasRitePanelShow()&&(firstLayoutFrame==UnityEngine.Time.frameCount||
                    g.GlobalMask&&g.GlobalMask.activeInHierarchy||g.OperationMask&&g.OperationMask.activeInHierarchy);
                if(!loading&&player==p.Pointer){
                    g.NeedUpdateHandCards=true;
                    firstLayoutFrame=-1;
                }
                siegeChanged=gearReorder=false;
            }
            if(fusionDirty&&filterFrame<0&&player==p.Pointer){
                fusionDirty=false;
                var seat=FusionSlot(g);
                if(seat&&seat.Index==fusionIndex&&seat.panel.Current.Pointer==fusionRite)
                    HighlightPage(p,seat,true);
                else ClearQualification();
            }
            if(badgesDirty&&filterFrame<0&&player==p.Pointer)RefreshBadges(g);
        }catch(Exception ex){Report(ex);}
    }
    static bool New(Card c)=>c!=null&&order.TryGetValue(c.Pointer,out var v)&&
        (v==0||v==-1&&Fresh(c.uid,first,next)&&!splitUids.Contains(c.uid));
    static void ClearQualification(){
        itemFocus=-1;
        qualified.Clear();slotScores.Clear();
        ClearFusion();
    }
    static void ClearFocus(){
        if(gearGains.Count!=0||itemGains.Count!=0)gearReorder=true;
        itemGains.Clear();itemBySlot.Clear();looseItems.Clear();
        gearBoard=IntPtr.Zero;gearGains.Clear();
        ClearQualification();gearScore=null;gearRite=IntPtr.Zero;gearDirty=false;HideMarks();
    }
    static IntPtr GearBoard(G g){
        if(!g||!g.HasRitePanelShow()||!g.ritePanel)return IntPtr.Zero;
        var rite=g.ritePanel.Current;
        return rite!=null&&!rite.start&&!rite.IsCleaned?rite.Pointer:IntPtr.Zero;
    }
    static readonly Dictionary<IntPtr,int> nextGains=new();
    // Prepare both the comparison and the badge from the same snapshot.
    // A fixed participant can already be seated before the first slot click.
    static void ScoreGear(G g){
        var board=GearBoard(g);
        if(board!=gearBoard&&filterFrame<0){
            if(gearGains.Count>0)gearReorder=true;
            HideMarks();
        }
        gearBoard=board;gearDirty=false;nextGains.Clear();
        try{
            if(board!=IntPtr.Zero&&equipmentCards.Count>0)CollectGains(g);
        }catch(Exception e){nextGains.Clear();Report(e);}
        // UpdateHandCardPos can run without UpdateHandCards. Queue one full
        // redraw only when the layout changed and no native filter owns it.
        PublishScores(gearGains,nextGains);
    }
    static void PublishScores(Dictionary<IntPtr,int> current,Dictionary<IntPtr,int> nextScores){
        if(current.Count==nextScores.Count&&nextScores.All(x=>current.TryGetValue(x.Key,out int n)&&n==x.Value))return;
        current.Clear();
        foreach(var entry in nextScores)current.Add(entry.Key,entry.Value);
        if(filterFrame<0)gearReorder=true;
    }
    static void CollectGains(G g){
        int key=FocusedSeat(g.ritePanel.Current);
        var provider=AppDomain.CurrentDomain.GetData("local.sultan.daily.gearGains")
            as Func<G,int,List<Card>,Dictionary<IntPtr,int>,bool>;
        if(provider?.Invoke(g,key,equipmentCards,nextGains)==true)return;
        // No wearer yet. Keep the attribute preview for an empty seat.
        if(key==0||gearScore==null)return;
        foreach(var card in equipmentCards){
            if(!CardExtensions.IsHandCard(card))continue;
            var cc=gameplay::CardExtensions.SafeGetController(card);
            if(cc&&cc.slot!=null)continue;
            int points=gearScore(card);
            if(points>0)nextGains[card.Pointer]=points;
        }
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
        gearRite=rite.Pointer;gearSlot=index;gearScore=score;gearDirty=true;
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
    static void SeatChanged(){
        QueueBadges();
        if(gearBoard!=IntPtr.Zero)gearDirty=true;
    }
    static void Placed(Seat __instance){
        SeatChanged();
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
    // A hand card and the open bag panel can have separate controllers.
    // Refresh after layout, once per dirty frame. Both views share one count.
    const int BagCount=4;
    const string DiamondName="StewardNewDiamond";
    const string LockName="StewardUnequipLock";
    const string PartName="StewardGearSlot";
    static readonly List<Card> equipmentCards=new();
    static readonly Dictionary<int,Card> protectedCards=new();
    static readonly int[] counts=new int[BagCount];
    static readonly TMPro.TextMeshProUGUI[] totals=new TMPro.TextMeshProUGUI[BagCount];
    static readonly Dictionary<int,Controller> bagViews=new();
    static Dictionary<(IntPtr face,string name),GameObject> shown=new(),painting=new();
    static Func<Player,Card,bool> LockQuery()=>
        AppDomain.CurrentDomain.GetData("local.sultan.daily.unequipLocked") as Func<Player,Card,bool>;
    static void LockChanged(Card c){
        if(c==null)return;
        if(LockQuery()?.Invoke(Common.Player,c)==true)protectedCards[c.uid]=c;
        else protectedCards.Remove(c.uid);
        SeatChanged();
    }
    // Observe complete clicks. Leave the original pointer handlers, selection,
    // card info, and drag/drop in control of the game.
    static (IntPtr player,int day,IntPtr view,IntPtr card,int pointer,Vector2 pos,float time) pressed,lastTap;
    static void CancelGearTap(){pressed=lastTap=default;}
    static bool Near(Vector2 a,Vector2 b){
        float x=a.x-b.x,y=a.y-b.y;
        float limit=Math.Max(12f,Screen.height*.01f);
        return x*x+y*y<=limit*limit;
    }
    static void GearPress(Controller __instance,Pointer __0){
        try{
            var c=__instance?__instance.card:null;
            var p=Common.Player;
            if(__0==null||__0.button!=Pointer.InputButton.Left||__0.dragging||p==null||c==null||
               __instance.slot!=null||!CardExtensions.IsChar(c)||!CardExtensions.IsHandCard(c)){
                CancelGearTap();return;
            }
            pressed=(p.Pointer,p.round,__instance.Pointer,c.Pointer,__0.pointerId,__0.position,Time.unscaledTime);
        }catch(Exception e){CancelGearTap();Report(e);}
    }
    static void GearRelease(Controller __instance,Pointer __0){
        var down=pressed;pressed=default;
        try{
            var p=Common.Player;
            var c=__instance?__instance.card:null;
            float now=Time.unscaledTime;
            if(down.view==IntPtr.Zero||__0==null||__0.button!=Pointer.InputButton.Left||
               __0.pointerId!=down.pointer||__0.dragging||!Near(__0.position,down.pos)||
               p==null||p.Pointer!=down.player||p.round!=down.day||c==null||c.Pointer!=down.card||
               __instance.Pointer!=down.view||__instance.slot!=null||__instance.longPressed||
               now<down.time||now-down.time>.32f){
                CancelGearTap();return;
            }
            if(lastTap.player!=down.player||lastTap.day!=down.day||lastTap.view!=down.view||
               lastTap.card!=down.card||lastTap.pointer!=down.pointer||!Near(lastTap.pos,down.pos)||
               now<lastTap.time||now-lastTap.time>.36f){
                lastTap=down;lastTap.time=now;return;
            }
            CancelGearTap();
            var toggle=AppDomain.CurrentDomain.GetData("local.sultan.daily.toggleUnequipLock") as Action<Card>;
            if(toggle==null||LockQuery()==null)return;
            toggle(c);
            LockChanged(c);
        }catch(Exception e){CancelGearTap();Report(e);}
    }
    static void QueueBadges(){badgesDirty=true;}
    static void HandRedrawn(G __instance){
        siegeChanged=gearReorder=false;
        QueueBadges();
        if(fusionRite!=IntPtr.Zero&&filterFrame<0)fusionDirty=true;
        RefreshGear(__instance);
    }
    static void BagCardDrawn(Card __0,Controller __result){
        try{
            // A pooled equipment cell may now show an ordinary item. Repaint
            // on every rebind so the previous slot label cannot follow it.
            if(!__result||__0==null)return;
            bagViews[__0.uid]=__result;
            QueueBadges();
        }catch(Exception ex){Report(ex);}
    }
    static void ClearBagViews(){bagViews.Clear();QueueBadges();}
    static void ClearFresh(){
        siege=0;siegeFirst.Clear();siegeChanged=false;
        itemGains.Clear();itemBySlot.Clear();looseItems.Clear();itemFocus=-1;
        gearBoard=IntPtr.Zero;gearGains.Clear();gearReorder=false;
        CancelGearTap();protectedCards.Clear();
        recent.Clear();equipmentCards.Clear();bagViews.Clear();badgesDirty=false;
        foreach(var go in shown.Values)if(go)go.SetActive(false);
        foreach(var go in painting.Values)if(go)go.SetActive(false);
        shown.Clear();painting.Clear();
        foreach(var text in totals)if(text&&text.transform.parent)text.transform.parent.gameObject.SetActive(false);
        Array.Clear(counts,0,counts.Length);
    }
    static void Tint(RectTransform rt,Color color){
        var image=rt.gameObject.AddComponent<Image>();
        image.raycastTarget=false;image.color=color;
    }
    // Read the card's own slot, not bonuses inherited from worn items.
    static string GearPart(Card c){
        var data=c.data;
        if(CardExtensions.GetTag(data,"weapon")>0)return "武";
        if(CardExtensions.GetTag(data,"cloth")>0)return "衣";
        if(CardExtensions.GetTag(data,"accessory")>0)return "饰";
        if(CardExtensions.GetTag(data,"animal_handling")>0)return "兽";
        return "特";
    }
    static void Badge(Controller cc,Card card,string name,string part=null){
        if(!cc||cc.slot!=null||cc.card?.Pointer!=card.Pointer||!cc.cardRender||!cc.gameObject.activeInHierarchy)return;
        var face=cc.cardRender.GetComponent<RectTransform>();
        if(!face)face=cc.rect;
        if(!face)return;
        var key=(face.Pointer,name);
        bool padlock=name==LockName;
        if(painting.ContainsKey(key))return;
        if(!shown.TryGetValue(key,out var go)||!go||go.transform.parent?.Pointer!=face.Pointer){
            var saved=face.Find(name);
            if(saved)go=saved.gameObject;
            else if(part!=null){
                // Below the equipment score, lock and name, on the visible left edge.
                var corner=new Vector2(.115f,.655f);
                var root=Overlay(face,PartName,corner,corner);
                go=root.gameObject;
                go.AddComponent<LayoutElement>().ignoreLayout=true;
                Tint(root,new Color(.79f,.61f,.29f,1f));
                Tint(Overlay(root,"Plate",Vector2.one*.055f,Vector2.one*.945f),new Color(.04f,.095f,.093f,.98f));
                var text=Overlay(root,"Part",Vector2.one*.065f,Vector2.one*.935f).gameObject.AddComponent<TMPro.TextMeshProUGUI>();
                text.raycastTarget=false;
                text.enableWordWrapping=false;text.enableAutoSizing=true;
                text.fontSizeMin=5;text.fontSizeMax=42;
                text.alignment=TMPro.TextAlignmentOptions.Center;
                text.color=new Color(1f,.90f,.62f,1f);
            }
            else if(padlock){
                var corner=new Vector2(.115f,.775f);
                var root=Overlay(face,LockName,corner,corner);
                go=root.gameObject;
                go.AddComponent<LayoutElement>().ignoreLayout=true;
                var dark=new Color(.055f,.115f,.105f,.98f);
                var gold=new Color(1f,.86f,.41f,1f);
                Tint(root,new Color(.63f,.46f,.18f,1f));
                Tint(Overlay(root,"Plate",Vector2.one*.045f,Vector2.one*.955f),dark);
                Tint(Overlay(root,"Shackle",new Vector2(.30f,.39f),new Vector2(.70f,.86f)),gold);
                Tint(Overlay(root,"Inset",new Vector2(.39f,.42f),new Vector2(.61f,.77f)),dark);
                Tint(Overlay(root,"Body",new Vector2(.20f,.15f),new Vector2(.80f,.56f)),gold);
                Tint(Overlay(root,"Keyhole",new Vector2(.45f,.26f),new Vector2(.55f,.45f)),dark);
            }
            else{
                var corner=new Vector2(.89f,.91f);
                var root=Overlay(face,DiamondName,corner,corner);
                go=root.gameObject;
                go.AddComponent<LayoutElement>().ignoreLayout=true;
                // A dark keyline, a bright gold rim and a warm inset. No font
                // dependency, button component, or new hit target on the card.
                root.localRotation=Quaternion.Euler(0,0,45);
                Tint(root,new Color(.16f,.075f,.015f,.98f));
                Tint(Overlay(root,"Gold",Vector2.one*.09f,Vector2.one*.91f),new Color(1f,.88f,.42f,1f));
                Tint(Overlay(root,"Facet",Vector2.one*.21f,Vector2.one*.79f),new Color(.91f,.55f,.055f,1f));
                Tint(Overlay(root,"Light",Vector2.one*.34f,Vector2.one*.66f),new Color(1f,.97f,.68f,1f));
            }
            go.transform.SetAsLastSibling();
        }
        var rt=go.GetComponent<RectTransform>();
        float width=face.rect.width;
        float side=(width>0?width:180f)*(part!=null?.20f:padlock?.165f:.10f);
        if(part!=null){
            var text=rt.Find("Part").GetComponent<TMPro.TextMeshProUGUI>();
            var sample=cc.cardRender.text;
            var font=sample&&sample.font?sample.font:TMPro.TMP_Settings.defaultFontAsset;
            if(text.font!=font)text.font=font;
            if(text.text!=part)text.text=part;
        }
        if(Math.Abs(rt.sizeDelta.x-side)>.1f)rt.sizeDelta=new Vector2(side,side);
        if(!go.activeSelf)go.SetActive(true);
        painting[key]=go;
    }
    static void CountBadge(G g,int bag,int value){
        var label=totals[bag];
        var plate=label?label.transform.parent:null;
        if(value<=0){
            if(plate&&plate.gameObject.activeSelf)plate.gameObject.SetActive(false);
            return;
        }
        var toggle=g.GetBagToggle(bag);
        if(!toggle)return;
        var parent=toggle.transform;
        if(!plate||plate.parent?.Pointer!=parent.Pointer){
            if(plate)plate.gameObject.SetActive(false);
            const string name="StewardNewCount";
            plate=parent.Find(name);
            if(plate)label=plate.Find("Count")?.GetComponent<TMPro.TextMeshProUGUI>();
            else{
                // The generated generic GetComponentInChildren<T> fails IL
                // verification on this build. Use its native Type overload.
                var sample=toggle.GetComponentInChildren(Il2CppType.Of<TMPro.TMP_Text>(),true)?.TryCast<TMPro.TMP_Text>();
                var rt=Overlay(parent,name,new Vector2(.55f,.59f),new Vector2(1f,1f));
                plate=rt;
                rt.gameObject.AddComponent<LayoutElement>().ignoreLayout=true;
                Tint(rt,new Color(.075f,.052f,.026f,.94f));
                label=Overlay(rt,"Count",Vector2.zero,Vector2.one).gameObject.AddComponent<TMPro.TextMeshProUGUI>();
                label.raycastTarget=false;
                label.font=sample&&sample.font?sample.font:TMPro.TMP_Settings.defaultFontAsset;
                label.alignment=TMPro.TextAlignmentOptions.Center;
                label.enableAutoSizing=true;label.fontSizeMin=5;label.fontSizeMax=21;
                label.enableWordWrapping=false;
                label.color=new Color(1f,.88f,.45f,1f);
            }
            totals[bag]=label;
        }
        if(!label)return;
        string text="+"+value;
        if(label.text!=text)label.text=text;
        if(!plate.gameObject.activeSelf)plate.gameObject.SetActive(true);
    }
    static void RefreshBadges(G g){
        badgesDirty=false;
        try{
            painting.Clear();
            Array.Clear(counts,0,counts.Length);
            foreach(var c in recent){
                if(!New(c)||!CardExtensions.IsHandCard(c))continue;
                int bag=c.bag;
                if((uint)bag>=BagCount)continue;
                var cc=c.gameObject?gameplay::CardExtensions.SafeGetController(c):null;
                if(cc&&cc.card?.Pointer==c.Pointer&&cc.slot!=null)continue;
                counts[bag]++;
                if(bag==page)Badge(cc,c,DiamondName);
                if(bagViews.TryGetValue(c.uid,out var view))Badge(view,c,DiamondName);
            }
            foreach(var c in protectedCards.Values){
                if(!CardExtensions.IsHandCard(c))continue;
                if(c.bag==page&&c.gameObject)Badge(gameplay::CardExtensions.SafeGetController(c),c,LockName);
                if(bagViews.TryGetValue(c.uid,out var view))Badge(view,c,LockName);
            }
            foreach(var c in equipmentCards){
                if(!CardExtensions.IsHandCard(c))continue;
                var cc=c.gameObject?gameplay::CardExtensions.SafeGetController(c):null;
                if(cc&&cc.card?.Pointer==c.Pointer&&cc.slot!=null)continue;
                bagViews.TryGetValue(c.uid,out var view);
                bool inHand=c.bag==page&&cc;
                if(!inHand&&!view)continue;
                var part=GearPart(c);
                if(inHand)Badge(cc,c,PartName,part);
                if(view)Badge(view,c,PartName,part);
            }
            foreach(var old in shown)if(!painting.ContainsKey(old.Key)&&old.Value)old.Value.SetActive(false);
            var previous=shown;shown=painting;painting=previous;painting.Clear();
            for(int bag=0;bag<BagCount;bag++)CountBadge(g,bag,counts[bag]);
        }catch(Exception ex){Report(ex);}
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
        if(filterFrame>=0)return;
        try{
            HideMarks();
            var p=Common.Player;
            if(gearGains.Count==0||p==null||p.Pointer!=player||gearBoard!=GearBoard(__instance)||Defer(__instance))return;
            int bag=p.BagIndex;
            foreach(var card in equipmentCards){
                if(card==null||card.bag!=bag||!card.gameObject||!CardExtensions.IsHandCard(card)||
                   !gearGains.TryGetValue(card.Pointer,out int points))continue;
                var cc=gameplay::CardExtensions.SafeGetController(card);
                if(!cc||cc.slot!=null||(cc.cardFlashController&&cc.cardFlashController.flash))continue;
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
    // The gem sockets check the broad "jewel" tag. The order checks the stone
    // family separately when the player confirms. Narrow the preview only.
    static Validator OrderFilter(G g,Validator original){
        if(original==null||g.CurrentSlot is not (2 or 3)||!g.HasRitePanelShow()||!g.ritePanel)return original;
        var rite=g.ritePanel.Current;
        if(rite==null||rite.start||rite.IsCleaned||Common.Player==null)return original;
        int order=rite.id,slot=g.CurrentSlot;
        bool pair=order==5006146;
        if(slot==3&&!pair)return original;
        if(order is not (5006145 or 5006146 or 5006147 or 5006149 or 5006150 or 5006155 or 5006156 or 5006157))return original;
        bool Matches(Card c){
            bool Has(string key)=>CardExtensions.GetTag(c,key,false)>0;
            return order switch {
                5006145=>Has("lock_188")||Has("lock_189")||Has("lock_190"), // emerald / ruby / sapphire
                5006146 or 5006149=>Has("lock_189")||Has("lock_190")||Has("lock_191"),
                5006147 or 5006150 or 5006155=>Has("lock_187")||Has("lock_188")||Has("lock_189"),
                5006156=>Has("lock_186")||Has("lock_187")||Has("lock_188"),
                5006157=>Has("lock_185")||Has("lock_186")||Has("lock_187"),
                _=>false
            };
        }
        var hand=PlayerExtensions.GetHandCards(Common.Player);
        if(hand==null)return original;
        // The noblewoman needs two stones, only one of which must match.
        // Check the other socket's size constraint even if the accent is chosen first.
        Seat other=null;
        Card fixedGem=null;
        if(pair){
            int adjacent=slot==2?3:2;
            var seats=g.ritePanel.Slots;
            for(int i=0;seats!=null&&i<seats.Count;i++){
                var seat=seats[i];
                if(seat&&seat.Index==adjacent){other=seat;break;}
            }
            if(!other||other.Slot==null)return original;
            fixedGem=other.Current;
            if(fixedGem==null&&rite.cards!=null&&adjacent<rite.cards.Count)fixedGem=rite.cards[adjacent];
            if(fixedGem!=null&&Matches(fixedGem))return original;
        }
        var candidates=new List<(Card card,bool match)>();
        var partners=new List<(Card card,bool match)>();
        for(int i=0,n=hand.Count;i<n;i++){
            var c=hand[i];
            if(c==null||c.count<=0||c.uid==fixedGem?.uid||!CardExtensions.IsHandCard(c))continue;
            bool here=original.Invoke(c);
            bool there=pair&&fixedGem==null&&other.IsCardSatisified(c);
            if(!here&&!there)continue;
            bool match=Matches(c);
            if(here)candidates.Add((c,match));
            if(there)partners.Add((c,match));
        }
        var allowed=new HashSet<IntPtr>();
        foreach(var x in candidates){
            if(pair&&fixedGem==null){
                if(!partners.Any(y=>(x.match||y.match)&&(y.card.uid!=x.card.uid||x.card.count>=2)))continue;
            }else if(!x.match)continue;
            allowed.Add(x.card.Pointer);
        }
        return (Validator)(Func<Card,bool>)(c=>c!=null&&allowed.Contains(c.Pointer));
    }
    // Replace only the display predicate, not the slot's validation or DropCard.
    static void FilterClick(G __instance,ref Validator __0){
        try{
            if(!Defer(__instance))__0=__instance.CurrentSlot==12?BookFilter(__instance,__0):OrderFilter(__instance,__0);
        }
        catch(Exception ex){Report(ex);}
        BeforeFilter(__instance,__0);
    }

    // Give valid cards priority over the new-card group during a slot search.
    // Only the game chooses the matching bags and the page cursor.
    static void BeforeFilter(G __instance,Validator __0){
        filterFrame=-1;
        searchedSlot=-1;searchedRite=IntPtr.Zero;
        ClearQualification();
        try{
            var p=Common.Player;
            if(p==null||__0==null||Defer(__instance))return;
            Prepare();
            if(player!=p.Pointer)return;
            if(__instance.CurrentSlot>=0&&__instance.HasRitePanelShow()&&__instance.ritePanel){
                searchedSlot=__instance.CurrentSlot;
                searchedRite=__instance.ritePanel.Current?.Pointer??IntPtr.Zero;
            }
            Func<Card,int> score=null;
            try{score=ClickScore(__instance);}catch(Exception e){Report(e);}
            if(itemBySlot.ContainsKey(searchedSlot))itemFocus=searchedSlot;
            bool prioritize=recent.Count>0||siegeFirst.Count>0||gearGains.Count>0||itemGains.Count>0||FusionSlot(__instance);
            if(!prioritize&&score==null)return;
            var hand=PlayerExtensions.GetHandCards(p);
            if(hand==null)return;
            filterFrame=UnityEngine.Time.frameCount;
            for(int i=0,n=hand.Count;i<n;i++){
                var card=hand[i];
                if(card==null)continue;
                bool scoring=score!=null&&CardExtensions.IsChar(card);
                if((!prioritize&&!scoring)||!__0.Invoke(card))continue;
                qualified.Add(card.Pointer);
                if(scoring)slotScores[card.Pointer]=score(card);
            }
            if(score!=null&&slotScores.Count>0){
                FocusSeat(__instance.ritePanel.Current,__instance.CurrentSlot,score);
                ScoreGear(__instance);
            }
        }catch(Exception ex){filterFrame=-1;ClearFocus();Report(ex);}
    }
    // 群龙无首 uses two cost slots marked is_enemy plus two special item
    // slots. Use the real slot predicate, including stack size and rarity.
    // Leave its automatic first slot and the game's bag navigation alone.
    static Seat FusionSlot(G g){
        if(!g||g.CurrentSlot<1||!g.HasRitePanelShow()||!g.ritePanel||g.HasCardInfoShow())return null;
        var rite=g.ritePanel.Current;
        if(rite==null||rite.id!=5001004||rite.start||g.ritePanel.slotPopsRunning)return null;
        var slots=g.ritePanel.Slots;
        for(int i=0;slots!=null&&i<slots.Count;i++){
            var s=slots[i];
            if(s&&s.Index==g.CurrentSlot&&s.Current==null&&s.Slot!=null&&!s.Slot.open_adsorb&&
               s.can_move&&s.gameObject.activeInHierarchy&&s.panel&&s.panel.Pointer==g.ritePanel.Pointer)return s;
        }
        return null;
    }
    static void RetireFusionViews(int previous,bool keepMatches){
        for(int i=0;i<previous;i++){
            var (cc,card)=fusionViews[i];
            if(keepMatches&&qualified.Contains(card))continue;
            try{
                if(!cc||cc.slot!=null||cc.card?.Pointer!=card||!cc.cardFlashController)continue;
                var flash=cc.cardFlashController;
                var face=flash.transform.parent;
                if(face&&Math.Abs(face.localScale.y-1.20f)<.001f)face.localScale=UnityEngine.Vector3.one;
                if(flash.flash)flash.flash=false;
            }catch(Exception ex){Report(ex);}
        }
        if(previous>0)fusionViews.RemoveRange(0,previous);
    }
    static void ClearFusion(){
        fusionRite=IntPtr.Zero;fusionIndex=-1;fusionDirty=false;
        RetireFusionViews(fusionViews.Count,false);
    }
    static void HighlightPage(Player p,Seat fusion,bool redraw){
        qualified.Clear();
        int previous=fusionViews.Count;
        if(fusion){fusionRite=fusion.panel.Current.Pointer;fusionIndex=fusion.Index;}
        int visible=p.BagIndex;
        var cards=p.cards;
        for(int i=0,n=cards.Count;i<n;i++){
            var c=cards[i];
            if(c==null||c.bag!=visible||!CardExtensions.IsHandCard(c)||!c.gameObject)continue;
            var cc=gameplay::CardExtensions.SafeGetController(c);
            if(!cc||cc.card?.Pointer!=c.Pointer||cc.slot!=null||!cc.cardFlashController)continue;
            var flash=cc.cardFlashController;
            if(fusion){
                if(!fusion.IsCardSatisified(c))continue;
                fusionViews.Add((cc,c.Pointer));
                // Give one pulse on click. Layout changes must not loop the flash.
                if(!redraw&&!flash.flash)flash.flash=true;
            }else if(!flash.flash)continue;
            qualified.Add(c.Pointer);
            // The game scales the flash object's parent, not the effect itself.
            var face=flash.transform.parent;
            if(!face)continue;
            float scale=face.localScale.y;
            if(Math.Abs(scale-1.10f)<.001f||fusion&&Math.Abs(scale-1f)<.001f)
                face.localScale=UnityEngine.Vector3.one*1.20f;
        }
        // A stack may have fallen below the cost during this redraw.
        RetireFusionViews(previous,true);
    }
    // Rank usable supplies in empty slots. The live slot predicate still
    // decides whether each card can actually be played.
    static readonly Dictionary<int,Dictionary<int,Func<Card,int>>> itemRules=new();
    static readonly Dictionary<IntPtr,int> nextItems=new();
    static bool SupplyCondition(JsonElement condition){
        if(condition.ValueKind!=JsonValueKind.Object)return false;
        foreach(var field in condition.EnumerateObject()){
            if(field.Name is "all" or "any"){
                if(SupplyCondition(field.Value))return true;
            }else if(Regex.IsMatch(field.Name,@"^(?:cost\.)?(?:消耗品|情报|天象|星象|consumable|intelligent|sky)(?:[>=]+)?$"))
                return true;
        }
        return false;
    }
    // Jewelry design accepts single items and one unit of a stack. Poetry
    // uses a plain optional item slot. Neither names the supply families.
    static bool GeneralMaterialSlot(JsonElement slot,JsonElement condition){
        if(condition.ValueKind!=JsonValueKind.Object||
           !condition.TryGetProperty("type",out var type)||type.ValueKind!=JsonValueKind.String||!type.ValueEquals("item")||
           !slot.TryGetProperty("is_empty",out var empty)||empty.ValueKind!=JsonValueKind.Number||!empty.TryGetInt32(out int optional)||optional!=1)return false;
        foreach(var field in condition.EnumerateObject()){
            if(field.Name is "type" or "!部队")continue;
            if(field.Name!="any"||field.Value.ValueKind!=JsonValueKind.Object||
               !field.Value.TryGetProperty("!可堆叠",out _)||!field.Value.TryGetProperty("cost.可堆叠",out _))return false;
        }
        return true;
    }
    // Read the actual dice expressions, ignoring repetitions at different
    // success thresholds. A term like s4.生存 applies to s4 only.
    static void ReadRolls(JsonElement node,HashSet<string> rolls){
        if(node.ValueKind==JsonValueKind.Array){
            foreach(var child in node.EnumerateArray())ReadRolls(child,rolls);
        }else if(node.ValueKind==JsonValueKind.Object){
            foreach(var field in node.EnumerateObject()){
                if(Regex.IsMatch(field.Name,@"^r\d+:")){
                    string roll=Regex.Replace(field.Name.Substring(field.Name.IndexOf(':')+1),@"\s+","");
                    roll=Regex.Replace(roll,@"e\([^()]*\)","0");
                    rolls.Add(roll.TrimEnd('<','>','='));
                }else ReadRolls(field.Value,rolls);
            }
        }
    }
    static Func<Card,int> SupplyScore(HashSet<string> rolls,string slot,bool general){
        var checks=new List<(string tag,int weight)[]>();
        foreach(string roll in rolls){
            var terms=new List<(string,int)>();
            foreach(Match m in Regex.Matches(roll,@"(?:^|\+)(0\.5\*)?(?:(s\d+)\.)?([\p{L}_]+)(?=$|[+-])")){
                if(m.Groups[2].Success&&m.Groups[2].Value!=slot)continue;
                string name=m.Groups[3].Value;
                string tag=name is "灵感" or "inspiration"?"inspiration":GapStat(name);
                if(tag!=null)terms.Add((tag,m.Groups[1].Success?1:2));
            }
            if(terms.Count>0)checks.Add(terms.ToArray());
        }
        if(checks.Count==0)return null;
        // Half-point units preserve weighted rolls. Compare one use, never
        // multiply by the size of a pile or add mutually exclusive branches.
        return c=>{
            // An unrestricted slot can also accept unrelated quest items.
            if(general&&CardExtensions.GetTag(c,"intelligent",false)<=0&&CardExtensions.GetTag(c,"sky",false)<=0)return 0;
            int best=0;
            foreach(var check in checks){
                int score=0;
                foreach(var term in check)score+=term.weight*CardExtensions.GetTag(c,term.tag,false);
                best=Math.Max(best,score);
            }
            return best;
        };
    }
    static Dictionary<int,Func<Card,int>> ItemRules(int id){
        if(itemRules.TryGetValue(id,out var found))return found;
        var rules=itemRules[id]=new();
        string path=Path.Combine(Paths.GameRootPath,"Sultan's Game_Data","StreamingAssets","config","rite",id+".json");
        if(!File.Exists(path))return rules;
        using var doc=JsonDocument.Parse(File.ReadAllText(path),
            new JsonDocumentOptions{CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true});
        if(!doc.RootElement.TryGetProperty("cards_slot",out var slots)||slots.ValueKind!=JsonValueKind.Object)return rules;
        var rolls=new HashSet<string>();
        foreach(var entry in slots.EnumerateObject()){
            if(entry.Name.Length<2||entry.Name[0]!='s'||!int.TryParse(entry.Name.Substring(1),out int key)||
               entry.Value.ValueKind!=JsonValueKind.Object||!entry.Value.TryGetProperty("condition",out var cond))continue;
            bool general=!SupplyCondition(cond);
            if(general&&!GeneralMaterialSlot(entry.Value,cond))continue;
            if(rolls.Count==0){
                ReadRolls(doc.RootElement,rolls);
                if(rolls.Count==0)break;
            }
            var score=SupplyScore(rolls,entry.Name,general);
            if(score!=null)rules[key-1]=score;
        }
        return rules;
    }
    static void ScoreItems(G g){
        itemBySlot.Clear();nextItems.Clear();
        try{
            if(gearBoard!=IntPtr.Zero&&looseItems.Count!=0){
                var panel=g.ritePanel;
                var rules=ItemRules(panel.Current.id);
                var slots=panel.Slots;
                bool filtered=false;
                for(int i=0;rules.Count>0&&slots!=null&&i<slots.Count;i++){
                    var seat=slots[i];
                    if(!seat||!rules.TryGetValue(seat.Index,out var score)||seat.Current!=null||
                       seat.Slot==null||seat.Slot.is_enemy||seat.Slot.open_adsorb||!seat.can_move||
                       !seat.gameObject.activeInHierarchy||!seat.panel||seat.panel.Pointer!=panel.Pointer)continue;
                    if(!filtered){
                        looseItems.RemoveAll(c=>{
                            if(!CardExtensions.IsHandCard(c)||CardExtensions.GetTag(c,"consumable",false)<=0)return true;
                            var view=gameplay::CardExtensions.SafeGetController(c);
                            return view&&view.slot!=null;
                        });
                        filtered=true;
                    }
                    var here=itemBySlot[seat.Index]=new Dictionary<IntPtr,int>();
                    foreach(var card in looseItems){
                        int points=score(card);
                        if(points<=0||!seat.IsCardSatisified(card))continue;
                        here[card.Pointer]=points;
                        if(!nextItems.TryGetValue(card.Pointer,out int prev)||points>prev)nextItems[card.Pointer]=points;
                    }
                }
            }
        }catch(Exception e){itemBySlot.Clear();nextItems.Clear();Report(e);}
        PublishScores(itemGains,nextItems);
    }
    // Numeric entry requirements can differ from the later dice roll. Compile
    // the small set of supported conditions once per event, without keeping
    // game objects or a live JsonDocument. Unknown conditions opt out.
    const int Unavailable=int.MaxValue;
    static readonly Dictionary<int,Dictionary<int,Func<Card,int>>> entryRules=new();
    static Func<Card,int> EntryGap(int id,int key){
        if(!entryRules.TryGetValue(id,out var rules)){
            entryRules[id]=rules=new();
            string path=Path.Combine(Paths.GameRootPath,"Sultan's Game_Data","StreamingAssets","config","rite",id+".json");
            if(!File.Exists(path))return null;
            using var doc=JsonDocument.Parse(File.ReadAllText(path),
                new JsonDocumentOptions{CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true});
            if(!doc.RootElement.TryGetProperty("cards_slot",out var slots)||slots.ValueKind!=JsonValueKind.Object)return null;
            foreach(var e in slots.EnumerateObject()){
                if(e.Name.Length<2||e.Name[0]!='s'||!int.TryParse(e.Name.Substring(1),out int n)||
                   e.Value.ValueKind!=JsonValueKind.Object||!e.Value.TryGetProperty("condition",out var cond)||
                   cond.ValueKind!=JsonValueKind.Object||!cond.TryGetProperty("type",out var type)||
                   type.ValueKind!=JsonValueKind.String||type.GetString()!="char")continue;
                bool numeric=false;
                var test=GapGroup(cond,false,ref numeric);
                if(numeric&&test!=null)rules[n]=test;
            }
        }
        return rules.TryGetValue(key,out var score)?score:null;
    }
    static Func<Card,int> GapGroup(JsonElement group,bool any,ref bool numeric){
        if(group.ValueKind!=JsonValueKind.Object)return null;
        var parts=new List<Func<Card,int>>();
        foreach(var field in group.EnumerateObject()){
            if(field.Name=="type"&&field.Value.ValueKind==JsonValueKind.String&&field.Value.GetString()=="char")continue;
            Func<Card,int> term;
            if(field.Name is "all" or "any")term=GapGroup(field.Value,field.Name=="any",ref numeric);
            else if(field.Value.ValueKind==JsonValueKind.Number&&field.Value.TryGetInt32(out int n))
                term=GapTerm(field.Name,n,ref numeric);
            else return null;
            // A separate scripted way to qualify (e.g. a particular courtier)
            // does not change the numeric alternative. A required unknown
            // condition, on the other hand, rules out that entire branch.
            if(term==null){if(any)continue;return null;}
            parts.Add(term);
        }
        if(parts.Count==0)return null;
        if(parts.Count==1)return parts[0];
        return c=>{
            int gap=any?Unavailable:0;
            foreach(var part in parts){
                int d=part(c);
                if(any){gap=Math.Min(gap,d);if(gap==0)break;}
                else{if(d>=Unavailable-gap)return Unavailable;gap+=d;}
            }
            return gap;
        };
    }
    static string GapStat(string s)=>s switch {
        "智慧" or "wisdom"=>"wisdom","社交" or "social"=>"social","魅力" or "charm"=>"charm",
        "战斗" or "battle"=>"battle","体魄" or "physique"=>"physique","魔力" or "magic"=>"magic",
        "生存" or "survival"=>"survival","隐匿" or "conceal"=>"conceal",_=>null
    };
    static Func<Card,int> GapTerm(string key,int n,ref bool numeric){
        if(key=="is")return c=>c.id==n?0:Unavailable;
        if(key=="!is")return c=>c.id!=n?0:Unavailable;
        if(key=="counter.7100005>=")return c=>PlayerExtensions.GetCounter(Common.Player,7100005)>=n?0:Unavailable;
        if(key is "!s3" or "!s4" or "!s9"){
            int index=key[2]-'1';
            return c=>{
                var seats=G.Inst.ritePanel.Slots;
                for(int i=0;i<seats.Count;i++){
                    var s=seats[i];
                    if(s&&s.Index==index)return s.Current==null?0:Unavailable;
                }
                return Unavailable;
            };
        }
        if(key=="已装备<"&&n==1)return c=>c.equips==null||c.equips.Count==0?0:Unavailable;
        bool banned=key.StartsWith("!",StringComparison.Ordinal);
        string gate=(banned?key.Substring(1):key) switch {
            "贵族"=>"noble","主角"=>"player","追随者"=>"adherent","男性"=>"man","女性"=>"female",
            "动物"=>"animal","怪物"=>"monster","黑暗知识"=>"dark_ knowledge","正教的信徒"=>"believer",
            "密教徒"=>"giaour","变身公主"=>"convert",_=>null
        };
        if(gate!=null&&n==1)return c=>(CardExtensions.GetTag(c,gate,false)>0)!=banned?0:Unavailable;
        if(n<0||n>10000)return null;
        if(key.StartsWith("f:",StringComparison.Ordinal)){
            var m=Regex.Match(key,@"^f:([^+]+)\+([^+-]+)([+-]\d{1,4})>=$");
            if(!m.Success||!int.TryParse(m.Groups[3].Value,out int offset))return null;
            var a=GapStat(m.Groups[1].Value);var b=GapStat(m.Groups[2].Value);
            if(a==null||b==null)return null;
            numeric=true;
            return c=>Math.Max(0,n-offset-CardExtensions.GetTag(c,a,false)-CardExtensions.GetTag(c,b,false));
        }
        string op=key.EndsWith(">=",StringComparison.Ordinal)?">=":
            key.EndsWith(">",StringComparison.Ordinal)?">":key.EndsWith("<",StringComparison.Ordinal)?"<":"";
        var stat=GapStat(key.Substring(0,key.Length-op.Length));
        if(stat==null)return null;
        numeric=true;
        if(op=="<")return c=>Math.Max(0,CardExtensions.GetTag(c,stat,false)-n+1);
        int need=op==">"?n+1:n;
        return c=>Math.Max(0,need-CardExtensions.GetTag(c,stat,false));
    }
    // An empty native match list is not permission to place a card. Only the
    // ordering comparator sees these negative scores. No highlights, bag
    // cursor, validation results or saved card positions are changed.
    static void ShowNearest(G g,Player p,Validator valid){
        if(valid==null||searchedSlot<0||searchedRite==IntPtr.Zero||!g.HasRitePanelShow()||
           !g.ritePanel||g.ritePanel.slotPopsRunning||g.HasCardInfoShow()||
           (g.CurrentSlot>=0&&g.CurrentSlot!=searchedSlot))return;
        var rite=g.ritePanel.Current;
        if(rite==null||rite.Pointer!=searchedRite||rite.start||rite.IsCleaned)return;
        Seat seat=null;
        var seats=g.ritePanel.Slots;
        for(int i=0;seats!=null&&i<seats.Count;i++){
            var s=seats[i];
            if(s&&s.Index==searchedSlot){seat=s;break;}
        }
        if(!seat||!seat.gameObject.activeInHierarchy||seat.Current!=null||seat.Slot==null||
           seat.Slot.is_enemy||seat.Slot.open_adsorb||!seat.can_move)return;
        var gap=EntryGap(rite.id,searchedSlot+1);
        if(gap==null)return;
        var hand=PlayerExtensions.GetHandCards(p);
        for(int i=0;hand!=null&&i<hand.Count;i++){
            var c=hand[i];
            if(c==null||!CardExtensions.IsChar(c)||!CardExtensions.IsHandCard(c))continue;
            var view=c.gameObject?gameplay::CardExtensions.SafeGetController(c):null;
            if(view&&view.card?.Pointer==c.Pointer&&view.slot!=null)continue;
            // A legal person in a different bag still takes precedence.
            if(valid.Invoke(c)){slotScores.Clear();return;}
            int missing=gap(c);
            if(missing>0&&missing<Unavailable)slotScores[c.Pointer]=-missing;
        }
        // The game can skip the layout pass entirely when its filter is empty.
        if(slotScores.Count!=0)g.NeedUpdateHandCards=true;
    }
    static void AfterFilter(G __instance,Validator __0){
        filterFrame=-1;
        bool matched=qualified.Count!=0||slotScores.Count!=0;
        qualified.Clear();
        QueueBadges();
        try{
            var p=Common.Player;
            if(p==null||p.Pointer!=player||Defer(__instance)){ClearFocus();return;}
            var fusion=FusionSlot(__instance);
            HighlightPage(p,fusion,false);
            foreach(var id in slotScores.Keys.Where(id=>!qualified.Contains(id)).ToArray())slotScores.Remove(id);
            if(!matched&&!fusion&&qualified.Count==0)ShowNearest(__instance,p,__0);
        }catch(Exception ex){ClearQualification();Report(ex);}
        finally{
            searchedSlot=-1;searchedRite=IntPtr.Zero;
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
            ArmGrip(__instance);
        }catch(Exception ex){Report(ex);}
    }
    // A dense hand can fan a raised card well outside its narrow resting strip.
    // A single transparent graphic follows just the visible face. It has no
    // handlers of its own: the native CardController still owns the drag.
    static Controller raised;
    static RectTransform hit,faceRect;
    static IntPtr raisedCard,raisedRite;
    static void ClearGrip(){
        raised=null;faceRect=null;raisedCard=raisedRite=IntPtr.Zero;
        if(hit&&hit.gameObject.activeSelf)hit.gameObject.SetActive(false);
    }
    static void BeginCarry(){
        CancelGearTap();
        try{ClearGrip();}catch(Exception e){Report(e);}
    }
    static void ResetGrip(Controller __instance){
        try{if(raised&&__instance&&raised.Pointer==__instance.Pointer&&!__instance.isMoveUp)ClearGrip();}
        catch(Exception e){Report(e);}
    }
    static bool CanGrip(G g,Controller view){
        if(!view||!view.isMoveUp||!view.isActiveAndEnabled||!view.IsInteractable()||view.slot!=null||
           !g||g.CurrentDrag!=null||!g.HasRitePanelShow()||!g.ritePanel||g.riteSettling||
           g.HasBagPanelShow()||g.HasCardInfoShow()||g.ritePanel.slotPopsRunning)return false;
        var rite=g.ritePanel.Current;
        var card=view.card;
        return rite!=null&&!rite.IsCleaned&&!rite.start&&card!=null&&CardExtensions.IsChar(card)&&
            CardExtensions.IsCurrentHandCard(card)&&view.cardRender&&view.cardRender.card?.Pointer==card.Pointer;
    }
    static void ArmGrip(Controller view){
        var g=G.Inst;
        if(!CanGrip(g,view))return;
        var render=view.cardRender;
        var face=render.bg&&render.bg.isActiveAndEnabled?render.bg.rectTransform:render.GetComponent<RectTransform>();
        if(!face||!face.IsChildOf(view.transform))return;
        if(!hit){
            hit=Overlay(view.transform,"StewardRaisedFace",Vector2.one*.5f,Vector2.one*.5f);
            hit.gameObject.SetActive(false);
            hit.gameObject.AddComponent<LayoutElement>().ignoreLayout=true;
            var area=hit.gameObject.AddComponent<Image>();
            area.color=Color.clear;area.canvasRenderer.cullTransparentMesh=false;
            area.raycastTarget=true;
        }else if(hit.parent?.Pointer!=view.transform.Pointer){
            hit.gameObject.SetActive(false);hit.SetParent(view.transform,false);
        }
        // Behind actual card controls; fill only gaps in the native hit area.
        hit.SetAsFirstSibling();
        raised=view;raisedCard=view.card.Pointer;raisedRite=g.ritePanel.Current.Pointer;faceRect=face;
        FitGrip();
    }
    internal static void FitGrip(){
        if(raisedCard==IntPtr.Zero)return;
        try{
            var g=G.Inst;
            if(!hit||!faceRect||!CanGrip(g,raised)||raised.card.Pointer!=raisedCard||
               g.ritePanel.Current.Pointer!=raisedRite||!faceRect.gameObject.activeInHierarchy||
               hit.parent?.Pointer!=raised.transform.Pointer||!faceRect.IsChildOf(raised.transform)){
                ClearGrip();return;
            }
            var box=faceRect.rect;
            var root=raised.transform;
            var lo=root.InverseTransformPoint(faceRect.TransformPoint(new Vector3(box.xMin,box.yMin,0)));
            var hi=root.InverseTransformPoint(faceRect.TransformPoint(new Vector3(box.xMax,box.yMax,0)));
            float w=Math.Abs(hi.x-lo.x),h=Math.Abs(hi.y-lo.y);
            // Skip recycled or transient layout rectangles, never cover the tray.
            if(w<2||h<w||h>w*4){ClearGrip();return;}
            var size=new Vector2(.94f*w,.94f*h);
            var center=(lo+hi)*.5f;
            if(hit.sizeDelta!=size)hit.sizeDelta=size;
            if(hit.localPosition!=center)hit.localPosition=center;
            if(!hit.gameObject.activeSelf)hit.gameObject.SetActive(true);
        }catch(Exception e){ClearGrip();Report(e);}
    }
    static void Compare(Card __0,Card __1,ref int __result){
        if(__0==null||__1==null)return;
        if(!order.TryGetValue(__0.Pointer,out int a)||!order.TryGetValue(__1.Pointer,out int b))return;
        // Keep every gold stack ahead of temporary slot and siege priorities.
        // Leave the native order between two stacks intact.
        if(a<0||b<0){
            if(a!=b)__result=a.CompareTo(b);
            return;
        }
        bool aScored=slotScores.TryGetValue(__0.Pointer,out int sa);
        bool bScored=slotScores.TryGetValue(__1.Pointer,out int sb);
        if(aScored!=bScored){__result=aScored?-1:1;return;}
        if(aScored&&sa!=sb){__result=sb.CompareTo(sa);return;}
        int focus=qualified.Contains(__1.Pointer).CompareTo(qualified.Contains(__0.Pointer));
        if(focus!=0){__result=focus;return;}
        if(gearGains.Count!=0){
            gearGains.TryGetValue(__0.Pointer,out int ga);
            gearGains.TryGetValue(__1.Pointer,out int gb);
            if(ga!=gb){__result=gb.CompareTo(ga);return;}
        }
        if(itemGains.Count!=0){
            var scores=itemFocus>=0&&itemBySlot.TryGetValue(itemFocus,out var focused)?focused:itemGains;
            scores.TryGetValue(__0.Pointer,out int ia);
            scores.TryGetValue(__1.Pointer,out int ib);
            if(ia!=ib){__result=ib.CompareTo(ia);return;}
        }
        if(siegeFirst.Count!=0){
            siegeFirst.TryGetValue(__0.Pointer,out int left);
            siegeFirst.TryGetValue(__1.Pointer,out int right);
            if(left!=right){__result=right.CompareTo(left);return;}
        }
        if(a!=b)__result=a.CompareTo(b);
        else if(a==0)__result=Issued(__1.uid).CompareTo(Issued(__0.uid));
        // Within older groups, retain the game's own comparison.
    }
}

public sealed class HandClock : UnityEngine.MonoBehaviour {
    public HandClock(IntPtr ptr):base(ptr){}
    public void Update()=>HandOrder.Tick();
    public void LateUpdate()=>HandOrder.FitGrip();
}

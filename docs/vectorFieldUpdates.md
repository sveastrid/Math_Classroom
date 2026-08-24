# Vector Fields menu — wiring the Functions / Vector Fields page swap

**Goal:** the graphing keyboard becomes a two-page notebook. `Functions` shows the existing
`Graphing Keyboard` (one equation, bounds, step sizes); `Vector Fields` shows the new
`Vector Fields Keyboard` (two equations, `Fx(x,y)=` and `Fy(x,y)=`). On the vector page the user
picks which of the two boxes to type into, the keys append to that box, and **Enter drops a set of
graph axes that every client in the room can see**. Drawing the field itself is a later pass.

**Audience:** the developer doing the work. Every file, line number, child index and serialized
value below was read out of the working tree on **2026-08-14** (branch `mr-passthrough`). Where a
number is quoted, it is the number that is in the file right now, not the one that was there when
the prefab was authored.

**Prerequisite:** read the *"Conventions that break silently"* section of `CLAUDE.md` first. Two of
those conventions — hardcoded child indices and `keyName` string dispatch — are the whole substance
of this task.

**Status:** §0–§9 applied on **2026-08-14**, in one pass, exactly as written below. `Assembly-CSharp`
compiles clean against Unity 6000.5.4f1 (Roslyn, zero errors; the only warnings are the pre-existing
obsolete-API ones). **Nothing has been run** — not in the Editor and not on a headset — so the whole
of §12 is still outstanding. §13 is untouched by design.

Two things below now read as history rather than instructions:

- **§0 and §2 are done.** `Background`'s child order is the §2 target order, so every index in
  `MenuControl.cs` resolves to the object it was written against again. §0 is kept because it is the
  clearest statement of *why* the sibling-order convention exists.
- **§7.2's optional rename was not taken.** `Function x`'s `keyName` is still `Function Name`, and
  the vector page's branch still matches on that string. Renaming it means changing both together.

§9 said to leave the redundant `graphOpen = false;` lines alone, and they were left alone — they are
now at `MenuControl.cs:126`, `138`, `563` and `634`, dead but harmless alongside the `CloseMenu()`
reset. Every other line number quoted below is a pre-change number; the file grew by ~180 lines.

---

## 0. Read this first — the Graphing Keyboard is broken in the working tree

The two new keys were inserted into `Graphing Keyboard.prefab` **in the middle of `Background`'s
child list**, at indices 8 and 9. That pushed `Error Message` from 8 → 10 and `Bounds` from 9 → 11.

| `Background` child | index at `HEAD` | index now |
| --- | --- | --- |
| `Function Name` | 0 | 0 |
| `Equation` | 1 | 1 |
| `Clear` | 2 | 2 |
| `Row1` … `Row5` | 3–7 | 3–7 |
| **`Vector Field`** | — | **8** |
| **`Functions`** | — | **9** |
| `Error Message` | 8 | 10 |
| `Bounds` | 9 | 11 |
| `Exit` | 10 | 12 |

`MenuControl.cs:225-246` resolves all twenty-two graph-menu widgets off those indices. Two of them
now land on the wrong object:

```csharp
// MenuControl.cs:226 — GetChild(8) is now the "Vector Field" key cube, not the TMP error label.
errorText = currentMenu.transform.GetChild(0).GetChild(8).GetComponent<TextMeshPro>();   // → null

// MenuControl.cs:227 — GetChild(9) is now the "Functions" key, which has exactly one child.
incrementKeys = currentMenu.transform.GetChild(0).GetChild(9).GetChild(13).gameObject;   // → throws
```

So pressing **Draw Function** on either menu today throws out of `MenuControl.Update()` at line 227,
after line 220 has already destroyed the menu you were on. The graphing keyboard appears, `graphOpen`
is never set (that happens at line 258, past the throw), and none of its keys do anything — until you
press Enter, at which point the trigger-up handler at line 472 parses `xMinText`, which was never
assigned, and throws again.

This is exactly the failure mode `CLAUDE.md` warns about ("New keys must be appended as the **last**
sibling"), and it is why both `Assets/Editor` menu commands call `SetAsLastSibling()`.

---

## 1. What already exists

### 1.1 The prefabs

Both keyboards exist and are fully authored. Every `keyInfo` in both prefabs has its `offMaterial` /
`onMaterial` wired to `Assets/Materials/OffKey.mat` / `OnKey.mat`, and the keys are assembled like
every other key in the project — `MeshFilter` + `MeshRenderer` + `BoxCollider` + `Rigidbody` +
`keyInfo`, tagged `key`. Nothing is half-built; there is no prefab authoring left to do beyond the
reorder in §2.

`Assets/Prefabs/Vector Fields Keyboard.prefab` (guid `70b0afc32598b7843bd78a46d1f328cb`, root fileID
`6942977869287929491`) is **referenced by no scene, no prefab and no script**. Same for
`Assets/Prefabs/Arrow.prefab`.

The two keyboards are positionally interchangeable. Their `Background` children carry identical local
transforms — position `(0.70250005, -0.133, -0.184)`, scale `(1.5, 1.25, 0.02)` — and the shared
`Vector Field` / `Functions` keys sit at identical local positions in both
(`(0.298, -0.375, -1.4)` and `(0.298, -0.287, -1.4)`). Instantiate one where the other was and the
swap reads as the keyboard changing, not as a new object appearing somewhere else.

> The `Vector Fields Keyboard` **root** has a non-zero serialized local position
> (`-1.30586, 0, -0.98075`) where the `Graphing Keyboard` root has `(0,0,0)`. This does not matter:
> `Instantiate(prefab, position, rotation)` sets the root's world pose outright. Do not "fix" it.

### 1.2 The code path Enter already needs

"Create a graph axis visible to all users" is a solved problem in this repo — it is the **Draw Grid**
key on `Menu1` / `Menu2`, and it is two lines (`MenuControl.cs:562-566`):

```csharp
CloseMenu();
drawLine.DrawGraphAxes();
```

`LineDrawer.DrawGraphAxes()` (`LineDrawer.cs:390-400`) instantiates the local `Graph Axis` prefab
1 m in front of and 0.5 m above the caller's camera, calls
`SetAxesAutoScale(-5,5,-5,5,-5,5, 1.2f, 1.2f, 1.2f)`, enqueues it on `UnpairedLines`, and calls
`netLineDraw.CreateNetworkGraphAxes(...)`. That is a ServerRpc
(`NetworkLineDrawer.cs:292-309`) which spawns `Network Graph Axis.prefab` with ownership, reparents
it under the caller's networked drawings container, and fans the geometry out with
`SetAxesClientRpc` (`NetworkLineDrawer.cs:377-402`). Late joiners are caught up by the `"Axes"` branch
of `LateSyncLinePointsServerRpc` (`NetworkLineDrawer.cs:82-101`).

**Reuse it verbatim.** No new RPC, no new networked prefab, no `DefaultNetworkPrefabs.asset` edit.

---

## 2. Step 1 (blocking) — restore the Graphing Keyboard's sibling order

Open `Assets/Prefabs/Graphing Keyboard.prefab` in Prefab Mode and drag `Vector Field` and `Functions`
to the **bottom** of `Background`, below `Exit`. Target order:

```
Background
   0  Function Name       7  Row5
   1  Equation            8  Error Message
   2  Clear               9  Bounds
   3  Row1               10  Exit
   4  Row2               11  Vector Field
   5  Row3               12  Functions
   6  Row4
```

This is a pure sibling reorder. These are 3D key cubes positioned by their `Transform`, not UI
elements in a layout group, so **nothing moves on screen**. It restores every index in
`MenuControl.cs:225-246` to the object it was written against, which is why it is the recommended fix.

The prefab is referenced by exactly one thing — `MenuControl.GraphMenu` on the `Menu Manager` object
in `SecondScene.unity` — so there are no nested-prefab overrides to reconcile.

| Alternative | Why not |
| --- | --- |
| Bump `GetChild(8)`→`GetChild(10)` and `GetChild(9)`→`GetChild(11)` on 13 lines of `MenuControl` | Works, but leaves the prefab violating the documented convention, so the next key added at the wrong place breaks it again. Also 13 lines of churn in the file you are about to edit for real reasons. |
| Rewrite the widget lookups as `Find("name")` | The right long-term answer for this prefab, but it is a separate change; do not tangle it with this feature. |

---

## 3. Step 2 — wire the prefab into `SecondScene`

1. `MenuControl.cs`, next to `public GameObject GraphMenu;` (line 26):

   ```csharp
   public GameObject VectorFieldMenu;
   ```

2. In `Assets/Scenes/SecondScene.unity`, select **`Menu Manager`** (the `MenuControl` component is
   the MonoBehaviour with script guid `baede078856fa4f43bf67ff16bccefb5`, serialized around line 617)
   and drag `Assets/Prefabs/Vector Fields Keyboard.prefab` into the new `Vector Field Menu` slot.

`MenuControl` is a plain `MonoBehaviour`, so the declaration-order rule that governs `seatControl`'s
`NetworkVariable`s does not apply here — put the field wherever it reads best.

The keyboard is local UI. It is never spawned over the network and must **not** be added to
`Assets/DefaultNetworkPrefabs.asset`.

---

## 4. Step 3 — `MenuControl` grows a third page

### 4.1 New state

Add beside the existing private fields (`MenuControl.cs:31-75`):

```csharp
private bool vectorOpen = false;

// Static for the same reason functionString/xMin/bigScale are (CLAUDE.md, "Conventions"):
// what the user typed survives closing and reopening the menu, and survives a scene reload
// within a session.
private static string xFunctionString = "";
private static string yFunctionString = "";
private static bool changingXFunction = true;   // which of the two boxes the keys type into

private TextMeshPro xFunctionText;
private TextMeshPro yFunctionText;
private keyInfo XFunctionKey;
private keyInfo YFunctionKey;
```

`errorText` is **reused**, not duplicated: the graph page and the vector page can never be open at the
same time, and re-pointing the single field on every page open means a reference to a destroyed
label can never survive a swap.

### 4.2 The dispatch in `Update()`

The trigger-down chain at `MenuControl.cs:132-465` is currently three cases. Insert the new one
*before* the `!graphOpen` case so it cannot be swallowed by it — this moves no existing code:

```csharp
if (deleteMenuOpen)
{
    // MenuControl.cs:134-156, unchanged
}
else if (vectorOpen)
{
    // NEW — §7
}
else if (!graphOpen)
{
    // MenuControl.cs:160-282, unchanged (main menu)
}
else  //when the graph menu is open
{
    // MenuControl.cs:286-464, plus the two branches in §7.1
}
```

---

## 5. Step 4 — extract `OpenGraphMenu()`

The graph menu is currently built inline inside the `"Graph"` branch (`MenuControl.cs:218-281`). It
now has a second caller — the `Functions` key on the vector page — so lift it into a method. Lines
220–280 move **verbatim**; the only changes are the three added lines at the end.

```csharp
public void OpenGraphMenu()
{
    Destroy(currentMenu);
    float distance = 1.3f;
    currentMenu = Instantiate(GraphMenu, myCam.position + distance * myCam.forward.normalized, Quaternion.identity);
    currentMenu.transform.rotation = myCam.rotation;
    currentMenu.transform.position += -.7f * currentMenu.transform.right;

    // ——— MenuControl.cs lines 225-280 move here unchanged ———
    //   functionText / errorText / incrementKeys / scaleSizeKeys / the four bounds labels /
    //   the three step labels / FunctionKey / XMinKey … SmallScaleKey, then FunctionKey.KeepOn(),
    //   changingFunction = true, the seven SetText calls, graphOpen = true, and the
    //   autoScaleZ / bigScale key states.

    vectorOpen = false;                                                   // NEW
    currentMenu.transform.GetChild(0).Find("Functions")                   // NEW — see §11.2
        .GetComponent<keyInfo>().KeepOn();
    ClearPointerState();                                                  // NEW — see §11.3
}
```

Then the `"Graph"` branch in the main-menu case collapses to:

```csharp
else if (currentPointer.currentLetter == "Graph")
{
    OpenGraphMenu();
}
```

`OpenGraphMenu()` deliberately does **not** touch `pointer`, `currentPointer`, `SceneManager`,
`RightDot` or `LeftDot`. Both of its callers are already inside an open menu, so `OpenMenu1()` /
`OpenMenu2()` (`MenuControl.cs:592-624`, `637-658`) have already put those in the right state. If you
ever add a path that opens a keyboard page directly from nothing, that path has to do the five lines
itself.

---

## 6. Step 5 — add `OpenVectorFieldMenu()`

```csharp
public void OpenVectorFieldMenu()
{
    Destroy(currentMenu);
    float distance = 1.3f;
    currentMenu = Instantiate(VectorFieldMenu, myCam.position + distance * myCam.forward.normalized, Quaternion.identity);
    currentMenu.transform.rotation = myCam.rotation;
    currentMenu.transform.position += -.7f * currentMenu.transform.right;

    Transform background = currentMenu.transform.GetChild(0);
    xFunctionText = background.Find("Equation x").GetComponent<TextMeshPro>();
    yFunctionText = background.Find("Equation y").GetComponent<TextMeshPro>();
    errorText     = background.Find("Error Message").GetComponent<TextMeshPro>();
    XFunctionKey  = background.Find("Function x").GetComponent<keyInfo>();
    YFunctionKey  = background.Find("Function y").GetComponent<keyInfo>();

    // "you are here" indicator — the GameObject is "Vector Field", the keyName is "Vector Fields".
    background.Find("Vector Field").GetComponent<keyInfo>().KeepOn();

    xFunctionText.SetText(xFunctionString);
    yFunctionText.SetText(yFunctionString);
    errorText.SetText("");

    changingXFunction = true;
    XFunctionKey.KeepOn();
    YFunctionKey.TurnOff();

    vectorOpen = true;
    graphOpen = false;
    ClearPointerState();
}
```

**Why `Find` by name here and indices on the graph page.** The graph page's indices are load-bearing
and already written; leave them alone. The vector page is brand new and will grow keys (bounds, arrow
density, a spacing control) before it settles, and every one of those additions would otherwise be
another chance to repeat §0. `MenuControl.cs:598-599` already resolves keys by name
(`GetChild(0).GetChild(0).Find("On")`), so this is not a new idiom in the file. The index table is in
§10 if you would rather match the surrounding style exactly.

---

## 7. Step 6 — the key handlers

### 7.1 Two new branches on the **graph** page

Both keys exist on the graphing keyboard and neither is handled, so today they fall through to the
`else` at `MenuControl.cs:450-463` and **append their own label into the equation** — pressing
`Vector Fields` types the literal string `Vector Fields` after `f(x,y)=`. Add these next to the
`"Plane"` branch:

```csharp
else if (currentPointer.currentLetter == "Functions")
{
    // Already on this page.
}
else if (currentPointer.currentLetter == "Vector Fields")
{
    // Commit the bounds boxes before the graph page goes away. graphOpen is still true here,
    // which is the flag StoreStaticVariables() checks.
    try { StoreStaticVariables(); }
    catch (FormatException) { }   // half-typed bounds box — §11.4. Losing the edit beats throwing.
    OpenVectorFieldMenu();
}
```

`OpenVectorFieldMenu()` owns `graphOpen = false` / `vectorOpen = true`, so the branch does not set
them itself. Same on the way back: `OpenGraphMenu()` owns both.

### 7.2 The **vector** page branch

`currentPointer.currentLetter` is the pressed key's `keyName` (`pointerControl.cs:22-37`), which is
not always the GameObject name:

| Key (GameObject) | `keyName` | Label | Action |
| --- | --- | --- | --- |
| `Function x` | `Function Name` | `Fx(x,y)=` | select the x box |
| `Function y` | `Function Name y` | `Fy(x,y)=` | select the y box |
| `Back` | `Back` | Back | drop the last character of the selected box |
| `Clear` | `Clear` | Clear | empty both boxes, reselect x |
| `Enter` | `Enter` | Enter | handled on trigger **up** — §8 |
| `Vector Field` | `Vector Fields` | Vector Fields | no-op, already here |
| `Functions` | `Functions` | Functions | swap to the graphing keyboard |
| everything else | `7`, `sin`, `pi`, `x`, `y`, `^`, … | — | append to the selected box |

```csharp
else if (vectorOpen)
{
    if (inputs.RightMainTriggerDown && currentMenu != null)
    {
        if (currentPointer.currentKey != null)
        {
            pressedKey = currentPointer.currentKey;
            pressedKey.MakeBigger();
        }

        if (currentPointer.currentLetter == "Enter")
        {
            // handled on trigger up, matching the graph page
        }
        else if (currentPointer.currentLetter == "Function Name")     // Fx(x,y)=
        {
            changingXFunction = true;
            XFunctionKey.KeepOn();
            YFunctionKey.TurnOff();
        }
        else if (currentPointer.currentLetter == "Function Name y")   // Fy(x,y)=
        {
            changingXFunction = false;
            YFunctionKey.KeepOn();
            XFunctionKey.TurnOff();
        }
        else if (currentPointer.currentLetter == "Back")
        {
            if (changingXFunction)
            {
                if (xFunctionString.Length > 0)
                {
                    xFunctionString = xFunctionString.Remove(xFunctionString.Length - 1);
                    xFunctionText.SetText(xFunctionString);
                }
            }
            else
            {
                if (yFunctionString.Length > 0)
                {
                    yFunctionString = yFunctionString.Remove(yFunctionString.Length - 1);
                    yFunctionText.SetText(yFunctionString);
                }
            }
        }
        else if (currentPointer.currentLetter == "Clear")
        {
            xFunctionString = "";
            yFunctionString = "";
            xFunctionText.SetText(xFunctionString);
            yFunctionText.SetText(yFunctionString);
            errorText.SetText("");
            changingXFunction = true;
            XFunctionKey.KeepOn();
            YFunctionKey.TurnOff();
        }
        else if (currentPointer.currentLetter == "Vector Fields")
        {
            // Already on this page.
        }
        else if (currentPointer.currentLetter == "Functions")
        {
            OpenGraphMenu();
        }
        else
        {
            if (changingXFunction)
            {
                xFunctionString += currentPointer.currentLetter;
                xFunctionText.SetText(xFunctionString);
            }
            else
            {
                yFunctionString += currentPointer.currentLetter;
                yFunctionText.SetText(yFunctionString);
            }
        }
    }
}
```

The shape is deliberately the same as the graph page's `changingFunction` / `tempString` pattern
(`MenuControl.cs:298-463`), so the two read alike.

> **Optional, 10 seconds.** `Function x`'s `keyName` is `Function Name` — the same string the
> graphing keyboard's own function-select key uses. It is not ambiguous at runtime (the two branches
> are disjoint) but it reads badly. Nothing references it yet, so renaming it to `Function Name x` in
> the prefab is free. Its `overrideNameChange` is `1`, so the `Fx(x,y)=` label will not be
> overwritten either way.

---

## 8. Step 7 — Enter

The trigger-up handler at `MenuControl.cs:472` runs for any menu with an `Enter` key. Until now only
the graphing keyboard had one, so it parses the bounds boxes unconditionally. The vector keyboard has
no bounds section at all, so it must be split — otherwise Enter on the vector page reaches
`int.Parse(xMinText.text)` against a destroyed label.

```csharp
if (pressedKey.keyName == "Enter" && vectorOpen)
{
    // Placeholder behaviour for this pass: the field itself is not drawn yet, so prove the page
    // round-trips by dropping a shared axis set — the same call the Draw Grid key makes.
    CloseMenu();
    drawLine.DrawGraphAxes();
}
else if (pressedKey.keyName == "Enter" && graphOpen)
{
    // MenuControl.cs:474-511, unchanged
}
else if (pressedKey.keyName == "On" && !seats.AssignedSeatsOn())
{
    ...
```

Adding `&& graphOpen` to the existing branch changes nothing about today's behaviour — `graphOpen` is
already `true` on every path that can reach it (set at `MenuControl.cs:258`, cleared at 504).

`xFunctionString` and `yFunctionString` are **not** cleared by Enter. They are static, so reopening
the page shows what the user typed and they can iterate. `Clear` is the way to empty them.

Ordering matters: `CloseMenu()` first, then `DrawGraphAxes()`. `DrawGraphAxes` reads `myCam` at call
time to place the axes, and the menu is in the way until it is gone. This is the order the `Draw
Grid` handler uses (`MenuControl.cs:562-566`).

`CloseMenu()` is safe to call from the vector page because it opens with `StoreStaticVariables()`,
which does nothing unless `graphOpen` — and the swap in §7.1 cleared that flag. This is the whole
reason the two pages need separate flags rather than one shared `keyboardOpen`.

---

## 9. Step 8 — let `CloseMenu()` own the page flags

`graphOpen` is currently cleared by whichever caller remembers to (`MenuControl.cs:114`, `126`, `504`,
`575`). With three pages instead of two that is one forgotten assignment away from a menu that thinks
it is still open. Move the resets into `CloseMenu()` (`MenuControl.cs:626-635`), **after**
`StoreStaticVariables()`, which reads `graphOpen` to decide whether the bounds boxes are worth
parsing:

```csharp
public void CloseMenu()
{
    StoreStaticVariables();
    Destroy(currentMenu);
    pointer.SetActive(false);
    currentMenu = null;
    SceneManager.SetActive(true);
    RightDot.SetActive(true);
    LeftDot.SetActive(true);
    graphOpen = false;     // NEW
    vectorOpen = false;    // NEW
}
```

Leave the existing `graphOpen = false;` lines where they are — they become redundant, not wrong, and
removing them is churn in code that works.

Add the small helper the two open methods call:

```csharp
private void ClearPointerState()
{
    pressedKey = null;
    if (currentPointer != null)
    {
        currentPointer.currentKey = null;
        currentPointer.currentLetter = "";
    }
}
```

---

## 10. Widget index reference

Recorded 2026-08-14. Use this to cross-check whatever you write; the `Find(...)` calls in §6 are
index-independent by design.

### `Vector Fields Keyboard.prefab` → `Background` (child 0 of the root)

| idx | GameObject | what it is |
| --- | --- | --- |
| 0 | `Function x` | key, `keyName` = `Function Name`, label `Fx(x,y)=` |
| 1 | `Function y` | key, `keyName` = `Function Name y`, label `Fy(x,y)=` |
| 2 | `Equation x` | `TextMeshPro` |
| 3 | `Equation y` | `TextMeshPro` |
| 4 | `Clear` | key |
| 5 | `Row1` | `7 8 9 sin Enter` |
| 6 | `Row2` | `4 5 6 cos Back` |
| 7 | `Row3` | `1 2 3 tan x` |
| 8 | `Row4` | `- 0 + ( ) y` |
| 9 | `Row5` | `* / ^ e pi .` |
| 10 | `Vector Field` | key, `keyName` = `Vector Fields`, `alwaysOn: 1` |
| 11 | `Functions` | key, `keyName` = `Functions` |
| 12 | `Error Message` | `TextMeshPro` |
| 13 | `Exit` | `TextMeshPro`, "Press X to Exit" |

There is no bounds section, no `Auto` / `Small` / `Big`, and no `Plane` key. Do not reach for
`xMinText` and friends anywhere inside the vector branch.

### `Graphing Keyboard.prefab` → `Background`, **after the §2 reorder**

`0 Function Name`, `1 Equation`, `2 Clear`, `3-7 Row1-Row5`, `8 Error Message`, `9 Bounds`,
`10 Exit`, `11 Vector Field`, `12 Functions`. `Bounds`' own children (`9.0`–`9.14`, including
`9.13 Increments` and `9.14 Scaling type`) are untouched by any of this.

---

## 11. Landmines

### 11.1 The unhandled-key fallback types its own label

Both keyboard branches end in an `else` that appends `currentPointer.currentLetter` to a string. Any
key you add and forget to handle silently becomes text in the user's equation. There is no compile
error and no exception — you find it by seeing `Vector Fields` in the middle of a function. Every new
key needs a branch, even if the branch is empty.

### 11.2 `alwaysOn: 1` pins a key *off* unless you call `KeepOn()`

`Functions` on the graphing keyboard and `Vector Field` on the vector keyboard both serialize
`alwaysOn: 1` — the "you are here" indicator. But their `MeshRenderer`s serialize `OffKey.mat`, and
`keyInfo.Start()` (`keyInfo.cs:19-27`) sets `currentMaterial = offMaterial` **without assigning it to
the renderer**; it only rewrites the label. Meanwhile `alwaysOn` makes `ChangeToOnMaterial()` a no-op
(`keyInfo.cs:48-55`), so hover cannot light the key either. Net result without the explicit
`KeepOn()` in §5 and §6: the current-page key looks permanently dead.

The same quirk is what makes the existing `FunctionKey.KeepOn()` at `MenuControl.cs:247` work — it
runs immediately after `Instantiate`, i.e. *before* the clone's `Start()`, and survives because
`Start()` never repaints the renderer. Keep new `KeepOn()` calls in the same position.

### 11.3 Ghost key presses across a page swap

The pointer is physically inside the key you just pressed, `Destroy` is deferred to end of frame, and
the replacement key sits at the *identical* local position (§1.1). The pointer therefore never leaves
a key volume, and `currentLetter` can carry the old page's key into the new page. `ClearPointerState()`
(§9) is the fix; `pointerControl.OnTriggerStay` (`pointerControl.cs:39-55`) re-arms `currentLetter`
from whatever the pointer is actually touching as soon as it is `""`, so nothing is lost.

`pressedKey` needs the same treatment for a different reason: it is a reference into the destroyed
menu. Unity's fake-null makes the trigger-up guard at `MenuControl.cs:469` skip it, which is why the
existing `Graph` key gets away with it — but relying on fake-null in code you are writing fresh is not
worth the saving.

### 11.4 `StoreStaticVariables()` can throw

`MenuControl.cs:690-703` runs `int.Parse` on all four bounds labels and `float.Parse` on the three
step labels, unguarded. A box the user tapped (which sets it to `""`, `MenuControl.cs:346-353`) and
never refilled throws `FormatException`. `CloseMenu()` has had this hole from the start; the `try`
in §7.1 is there so the new page-swap path does not widen it. Losing an uncommitted bounds edit is
strictly better than throwing halfway through a menu swap.

### 11.5 Drawing pairing order

`DrawGraphAxes()` enqueues exactly one local object on `LineDrawer.UnpairedLines` and requests
exactly one network object, and the twin's `NetLineControl.Start()` dequeues in order on the owner
(`NetLineControl.cs:13-20`). That invariant holds as long as nothing else enqueues between the two.
Do not batch Enter into "draw axes *and* something else" without re-reading the dual-copy section of
`CLAUDE.md` first.

### 11.6 `MenuControl.Update()` early-returns unless `currentAction == "listening"`

`MenuControl.cs:86-89`. Menus and drawing are mutually exclusive. Nothing in this change interacts
with it, but it is why a menu can appear to ignore input if a grip or trigger state got stuck.

---

## 12. Test plan

**In the Editor** — this catches the wiring, not the interaction. The hands are driven by
`TrackedPoseDriver`s with no device attached, and `InputReader`'s keyboard fallback covers buttons and
joysticks only (`InputReader.cs:8-11`), so aiming the pointer at a specific key is unreliable at best.
Budget on-device time for the key-by-key pass.

1. Enter Play mode from **`OpeningScene`** and host a room (empty room code → Enter). `SecondScene`
   cannot be played standalone: `Network Manager` exists only in `OpeningScene` and reaches
   `SecondScene` through `PersistentObject`, so `MenuControl.Start()` (`MenuControl.cs:79`) throws
   without it.
2. In `SecondScene`, check the `Menu Manager` inspector: the new `Vector Field Menu` slot is filled.
3. Press `X`. Menu1 opens (you are the room owner). No console errors.

**On a headset, single user:**

4. `Draw Function` → the graphing keyboard opens with `Functions` lit and every widget alive
   (this is the §2 regression check — `Auto`, the bounds boxes and the step boxes must all work).
5. `Vector Fields` → the vector keyboard appears in the same place, with `Vector Field` lit,
   `Fx(x,y)=` selected, and both equation boxes showing whatever was there before.
6. Type into `Fx`. Tap `Fy(x,y)=`; the highlight moves and further keys land in the y box.
   `Back` deletes from the selected box only. `Clear` empties both and reselects x.
7. `Functions` → back to the graphing keyboard, with the bounds and step values you left there.
   Bounce between the two pages several times; the strings on both must persist.
8. Press `X` on the vector page — the menu closes cleanly and nothing throws.
9. `Enter` → the menu closes and a set of axes appears 1 m ahead and 0.5 m up.

**Two clients** (host in the Editor, join from a device build — there is no ParrelSync in this repo):

10. Enter on the client → the axes appear on the host, in the same world position.
11. Join a **third** client after the axes exist → they see them (this exercises the `"Axes"` branch
    of `LateSyncLinePointsServerRpc`).
12. Delete All on the teacher's menu removes them.

---

## 13. Not in this pass

- **Drawing the field.** `Assets/Prefabs/Arrow.prefab` exists — a root `Arrow` with a `Shaft` and a
  `Tip` built from two cylinders; meshes and capsule colliders only, no scripts, no `NetworkObject`,
  untagged, referenced by nothing. It is art, not a component. Rendering a field means a new renderer
  class alongside `FunctionRenderer`, a networked prefab registered in `DefaultNetworkPrefabs.asset`,
  and a replication path modelled on `CreateNetworkGraph` — function strings plus bounds over the
  wire, arrows re-derived client-side.
- **Validating the two expressions.** `FunctionEvaluator.EvaluateFunction` throws
  `InvalidOperationException` with user-facing messages (`FunctionEvaluator.cs`), which is how the
  graph page fills its error label (`MenuControl.cs:506-509`). The vector page has an `Error Message`
  label wired and ready; it just has nothing to say yet. A one-line `EvaluateFunction(xFunctionString,
  0, 0)` inside a `try` on Enter would light it up when the field work starts.
- **Bounds for the field.** The vector keyboard has no bounds section, so the axes Enter drops are
  hardcoded ±5 by `DrawGraphAxes()`. When the field becomes real it will need either its own bounds
  row or a shared set lifted from `MenuControl`'s statics.

---

## 14. Checklist

- [x] `Graphing Keyboard.prefab`: `Vector Field` and `Functions` moved to last siblings of `Background` (§2)
- [ ] Graphing keyboard verified working again — bounds, steps, `Auto`, `Enter` (§12 step 4)
- [x] `public GameObject VectorFieldMenu;` added and assigned on `Menu Manager` in `SecondScene` (§3)
- [x] `vectorOpen`, the two static strings, `changingXFunction`, and the four widget fields added (§4.1)
- [x] `else if (vectorOpen)` inserted ahead of `else if (!graphOpen)` (§4.2)
- [x] `OpenGraphMenu()` extracted; `"Graph"` branch reduced to a call (§5)
- [x] `OpenVectorFieldMenu()` added (§6)
- [x] `Functions` / `Vector Fields` branches added to the **graph** page (§7.1)
- [x] Vector page key handlers added (§7.2)
- [x] `Enter` split on `vectorOpen` / `graphOpen` (§8)
- [x] `CloseMenu()` clears both page flags; `ClearPointerState()` added and called (§9)
- [ ] Two-client test: axes created on one client visible on the other, and on a late joiner (§12)

Everything unticked is §12. The code is written and compiles; none of it has been exercised.

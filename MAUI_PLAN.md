# Moving the phone app to C# (.NET MAUI)

**Status (2026-12-29):** steps 1 to 3 are done, and step 4 (the one-phone workout) is under way. The Kotlin app is still the one to work out with, and `DESIGN.md` describes it. This plan is for review by everyone working on the repo, human or AI.

## Why

- The project owner has 25 years of C# and can review it. Nobody has been reviewing the Kotlin.
- One engine. Rep counting will move to the phone, and C# lets the phone and the Brain use the same `SpotCheck.Core` instead of keeping two copies in step.
- A future iPhone app could reuse the engine, networking, workout flow and most screens.

A throwaway test app was tried on both phones on 2026-12-28:

| Question | Result |
|---|---|
| Pose speed, full model, someone in view | Fold about 15.7/s (Kotlin 16.4/s, on a newer MediaPipe). Pixel 5 about 14/s in good light |
| Existing engine, unchanged | Ran and counted reps, about 0.04 ms per frame |
| Companion Bluetooth | Recovered from Bluetooth off/on and app restarts |
| Long run | 23 min on the Pixel 5, 32 min on the Fold: no crashes, no slowdown from heat |
| Android 17 home network | Reached the Brain |

Sign-in, fingerprint unlock, web pages, speech and rear display were tried afterwards; see step 1. A Bluetooth drop during a set was tested in step 2, with the C# companion and the Kotlin main phone.

## Decisions

| Topic | Decision |
|---|---|
| Screens | XAML with view models |
| Minimum version | Android 13 (API 33), same as Kotlin. No code for older phones |
| Kotlin app | Bug fixes only. **It is not deleted** until the owner says so |
| Rear display | Wanted, but not required. The front camera is enough to start with. It worked in the step 1 test |
| Companion camera | Fully off except during alignment and sets |
| Install | Beside the Kotlin app, under the temporary ID `app.spotcheck.maui` *(proposed)* |

## Principles

1. **Match first, improve later.** Steps 2–6 reproduce today's app. Only the companion camera change is new.
2. **The Brain and the wire formats don't change** until step 7. Either app works with the same Brain, and a C# phone pairs with a Kotlin one. Each new half is tested against the working Kotlin half first.
3. **Don't translate `MainActivity.kt` line by line.** It mixes workout state, timers, permissions and UI. That logic becomes ordinary C# classes with tests.
4. **Pages don't own the camera, Bluetooth or the workout.** Android can recreate a page at any time. In the test app that left two copies running.
5. **Phone-specific code sits behind small interfaces**, so the workout code never mentions Android.

## Layout

```text
dotnet/src/SpotCheck.Core, SpotCheck.Protocol   unchanged, referenced directly
dotnet/src/SpotCheck.Phone.Core                 plain net11.0: workout flow, Brain connection, companion roster, view models, interfaces
dotnet/src/SpotCheck.Phone.App                  MAUI: XAML pages, skeleton drawing, Platforms/Android
dotnet/tests/SpotCheck.Phone.Core.Tests         no phone, database or Brain needed
```

- Interfaces in `SpotCheck.Phone.Core`: pose source, companion link, main-phone link, speech, secure token store, sign-in, device settings.
- Two solution files over the same projects:
  - `SpotCheck.slnx`: Brain, Core, Data, Protocol, `SpotCheck.Phone.Core` and all tests. Plain `net11.0`, so it builds and tests anywhere, including Debian and Docker, without the MAUI workload.
  - `SpotCheck.All.slnx`: all of that plus `SpotCheck.Phone.App`. This is the one to open in Visual Studio.
  - A new project goes in both, except projects that need the MAUI workload. Commands name the solution, because `dotnet build` with no name fails when a folder has two.
- C# style follows `.editorconfig`, as in the rest of `dotnet/`.

## Steps

### 1. Test the unknowns: passed 2026-12-28
Tested in the throwaway app, on the Fold (Android 17):

| Test | Result |
|---|---|
| Sign in with PKCE through the system browser | Works |
| Save the refresh token by fingerprint, then unlock it after an app restart | Works |
| Open the saved token without a recent fingerprint | Refused by the phone, as it should be |
| Silent refresh, with the rotated token saved again | Works |
| Gym and profile web pages through `spotcheckHost` | Work, and leaving the Brain's address is blocked |
| Spoken cue lowers music | Works |
| Spoken debrief | Speaks, asks Android to pause other audio, and gives it back. Not confirmed with music playing |
| Volume button | The phone's own button reaches the app. The owner's tripod remote sends volume up, so it needs no code of its own; not yet tried with the C# app |
| Rear display | Works, using `WindowAreaControllerCallbackAdapter` instead of a Kotlin flow |

**Not tested on the Pixel 5:** sign-in and fingerprint saving. It opened the app and started speech normally.

**Worth knowing for the real app:**
- MAUI's `WebView` opens `about:blank` before the real page. The rule that keeps web pages on the Brain's address must allow it, or every page stays blank.
- The sign-in logic needs no Android code apart from opening the browser and storing the token, so it can live in `SpotCheck.Phone.Core`.
- The rear camera still has to be selected while the rear display is active.

### 2. Companion, used with the Kotlin main phone: passed 2026-12-28
The smallest useful piece, and it holds most of the risk: Bluetooth, camera and pose detection. The Kotlin app stays unchanged as the main phone, so anything that breaks is in the new code.
- One screen: privacy banner, Bluetooth and tracking state, battery and temperature, true black and dimmed.
- Pairing, clock sync, automatic recovery and the full-body check, ported from the Kotlin companion.
- Camera on only while the main phone asks for it (alignment, countdown, set). The pose model stays loaded. If the link drops during a set, the camera stays on for a short grace period. The screen says when the camera is off.

**Done when**, with the Kotlin app on the Fold as main phone:
- It pairs, and a two-phone set is saved with frames from both.
- Its frame rate matches the Kotlin companion's, compared from recordings.
- It recovers from Bluetooth off and on, an app restart, and a drop during a set.
- Its camera is off between sets and back in time for the next one, including a set started from the remote, which skips the countdown.

This checks the companion's half of the link only. The main phone's half comes in step 5.

| Check (Pixel 5, Kotlin app on the Fold) | Result |
|---|---|
| Two-phone set | Paired first time. A real set of squats was saved with frames from both, and 6 reps counted |
| Frame rate | 14.7–14.9 per second in sets of 23 seconds and longer. The Kotlin companion's similar sets ran at 15.0–15.1 |
| Bluetooth off for 5 seconds during a set | Frames were back in the recording 1–2 seconds after it was turned on. The camera stayed on |
| Bluetooth off and on, or app restarted, between sets | Reconnected in 1–2 seconds, without pairing again |
| Camera between sets | Off 10 seconds after each set |
| Set started without the countdown | First picture 0.4 seconds after the camera was asked for. First frame at the Brain 0.7 seconds into the set, before the Fold's own at 0.9 |

Not explained for certain: one set's first companion frame came 3.5 seconds late. Only one of the lifter's shoulders was in its picture. The app now logs when the first picture and first person arrive, in case it happens again.

### 3. App skeleton
- Mode picker, Brain setup, home-network permission, sign-in, lobby, menu, Brain status light, web pages, light/dark/system themes.
- Try the MAUI Windows target with a recorded skeleton, for working on screens without a phone. Drop it if it costs more than it saves.

**Done when:** you can sign in and see your gyms, and a second sign-in with another account shows nothing from the first.

**Status:** done. Setup, wrong addresses, the Back button, companion pairing, and the light and dark themes were checked on the Pixel 5, and so were signing in, the lobby, the menu, Gym Builder and signing out. On the Fold, the home-network prompt (Android 17) and rotating the screen work too. A second account is covered only by automated tests so far: the sign-in provider has one user, so trying it on a phone waits until there is another.

Differs from the Kotlin app on purpose:
- The saved sign-in is deleted only when the provider says it has ended, never because the phone is offline.
- "Ask who is signing in" survives closing the app after signing out, and signing out also clears what the web pages stored.
- Gyms that couldn't be loaded aren't shown as "no gyms yet". They load by themselves once the Brain answers.

The Windows target wasn't tried. It would need stand-ins for the camera, Bluetooth, fingerprint and sign-in, and building to a phone takes 1–2 minutes.

### 4. One-phone workout
- Up Next, alignment, countdown, live set, rest, instructions, exercise picker, remote button, spoken cues.
- Sticking with the lifter when someone else is in view.
- Brain connection with reconnect, unanswered requests sent again, and save status.

**Done when:** a full workout is saved, including one where Wi-Fi drops during a set.

**Status:** under way.
- Done: the Brain connection, Up Next, countdown, live set, rest, exercise picker, remote button and save status. On the Pixel 5, a set ended while the connection was cut was saved after it came back. That was tested over USB with a made-up sign-in and no camera.
- Alignment, the skeleton, sending poses to the Brain, and spoken cues are written. Tried on the Pixel 5 with the real sign-in on 2026-12-29: in a 20-second set, the Brain got 15.0 poses per second with no gap over 0.11 s, and the set was saved. Only the upper body was in view, so no reps were expected.
- **Not yet tried:** counting real reps, form cues and red joints, a second person in view, music getting quieter, and a Wi-Fi drop with the camera on.
- The Brain has no rules for the plank yet (there is a draft in `exercises/drafts/`), so it refuses those sets and they aren't saved. The C# app says so.

Differs from the Kotlin app on purpose:
- Form cues and camera placement are on the Up Next screen instead of in a dialog.
- The Back button never ends a set, and asks before ending the workout.
- A set the Brain refused is reported as not saved.
- A set with no reps says so instead of "Clean reps!".
- The Ask Coach button is left out until it does something.
- The skeleton keeps the camera's proportions instead of being stretched to fill the screen, and the dashed line is the edge of what the camera sees.
- In landscape, the skeleton takes one half of the screen and everything else the other.
- Opening a web page turns the camera off, except during a set, because the privacy banner isn't on that page.
- Without the camera permission it says that reps aren't counted. The Kotlin app plays a made-up squat instead and sends it to the Brain.
- The companion also stays with whoever is nearest to where the lifter just was. The Kotlin companion takes the first person the model lists.

### 5. Main phone with companions
- Finding, pairing and unpairing companions, keeping their slots, clock sync, noticing a silent one and reconnecting to it.
- Alignment with both skeletons.
- A companion stays with its main phone. Today, in both apps, a second phone that connects takes over, and the first one's commands are still obeyed. The fix must not slow down reconnecting: the main phone can come back with a new Bluetooth address before the companion notices the old link is gone.

**Done when:** the C# main phone completes a two-phone workout with a C# companion and with a Kotlin one, and a Bluetooth drop during a set recovers.

### 6. Side by side
- Go through the checklist below on both apps, then do real workouts on the C# one.
- Update `DESIGN.md`, `PROTOCOL.md` and `README.md` to describe the C# app.

**Done when:** the owner would pick the C# app for a real workout. The Kotlin code stays in the repo.

### 7. Count reps on the phone
Planned separately once step 6 is done. Agreed so far: the phone runs the live engine, and the Brain handles storage, coaching and tuning. Exercise files are downloaded, cached and only swapped between sets. Finished sets wait on disk until they're sent. The Brain, the protocol and both documents change here.

### Later
Rear display (if it didn't fit earlier), older companion phones (Android 10, when an Essential Phone is available to test on), looking for one person instead of two (24/s instead of about 16/s on the Fold, but it must still stick with the lifter), iPhone.

## Behaviour that must not get lost

- [ ] The privacy banner is on every camera screen, and only image analysis is bound: never preview or video.
- [ ] Companion Mode needs no Brain address and no sign-in.
- [ ] Signing out, or leaving Spotter Mode during a set, saves that set first. Signing out also clears all account and workout data, and the next sign-in asks who you are.
- [ ] The app reconnects between *Start Workout* and *End Workout*, at once when a network returns, and stops only if the Brain refuses the account.
- [ ] A restarted Brain is told about the set in progress.
- [ ] The lobby checks `/health` and never opens a workout.
- [ ] Being offline never deletes the saved sign-in; only a refusal from the provider does. *(The Kotlin app gets this wrong, see below.)*
- [ ] A 403 account goes to `/enroll`.
- [ ] Speech is warmed up at launch, "Go" stays up for 1.5 s, and music gets 350 ms to duck before speech.
- [ ] Red joints clear after 2.5 s and cue text after 3.5 s.
- [ ] Volume keys control sets only in Live Set and Rest, and ignore repeats within a second.
- [ ] A silent companion is noticed within about 8 s, keeps its slot, and reconnects without being asked. An unpaired one stays unpaired.
- [ ] The screen stays on, and is dimmed in Companion Mode.
- [ ] Alignment, Live Set and Companion screens are true black.

The 22 Kotlin tests cover part of this list. Each gets a C# version, unless an existing C# test already covers it.

## Risks

| Risk | Plan |
|---|---|
| Rear display is an experimental Android feature and could change | Not required, and it worked in step 1 |
| The MediaPipe package has one maintainer and is version 1.4.0 (Kotlin uses 1.5.0) | Google's libraries inside it are unmodified, so we could maintain the thin C# layer ourselves |
| Bluetooth took the most fixing in Kotlin | Port the final behaviour, and repeat the same drop tests on both phones |
| Two apps drift apart | Kotlin gets bug fixes only, and each fix is noted here until the C# app has it |

## Needed from the owner

- Nothing at the sign-in provider for now: the existing phone redirect address works. While both apps are installed, Android may ask which one should finish the sign-in.
- Time with both phones at the end of steps 2–6.

## Kotlin fixes to carry over

None beyond commit `403c3af`, which this plan already covers.

**Known Kotlin bug, not fixed yet:** in `AppAuthSessionManager.unlockWithBiometrics`, any failure while restoring a session clears the saved sign-in, including having no network. Found by reading the code, not reproduced.

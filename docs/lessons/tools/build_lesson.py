#!/usr/bin/env python3
"""Build a lesson's slide viewer, PDF, narration and video from its slide source.

    python3 docs/lessons/tools/build_lesson.py <lesson-dir> [site|pdf|frames|audio|video|publish|all]

The slide files are the single source: each slide's <aside> is both its speaker
notes and its narration. Outputs:

    <lesson>/index.html              slide viewer (committed, served by GitHub Pages)
    <lesson>/<name>.pdf              vector PDF of the slides (committed)
    <lesson>/dist/                   frames, narration, video (ignored by git)

`all` runs site, pdf, frames, audio and video. `publish` uploads the video to the
GitHub Release tagged `lessons` (needs the gh CLI), where the Pages workflow finds it.
"""
import html, json, os, re, shutil, subprocess, sys, urllib.request
from pathlib import Path

LESSONS = Path(__file__).resolve().parent.parent
FONTS = LESSONS / "assets" / "fonts"
CACHE = Path(os.environ.get("LESSON_CACHE", Path.home() / ".cache" / "small-graph-lessons"))
KOKORO = "https://github.com/thewh1teagle/kokoro-onnx/releases/download/model-files-v1.0/"
VOICE = os.environ.get("LESSON_VOICE", "af_heart")
RELEASE_TAG = "lessons"
W, H, FPS = 1920, 1080, 30
LEAD, TAIL, XFADE, END_HOLD = 0.6, 1.0, 0.5, 1.5


# ---------- slide source ----------

def load(lesson: Path):
    deck = json.loads((lesson / "slides" / "deck.json").read_text())
    css = (lesson / "slides" / "deck.css").read_text()
    slides = []
    for sid in deck["order"]:
        src = (lesson / "slides" / "slides" / f"{sid}.html").read_text()
        m = re.search(r"<aside>(.*?)</aside>", src, re.S)
        notes = html.unescape(m.group(1).strip()) if m else ""
        title = re.search(r'data-title="([^"]*)"', src) or re.search(r"<h[12][^>]*>(.*?)</h[12]>", src, re.S)
        title = re.sub(r"<[^>]+>", " ", title.group(1)) if title else sid
        slides.append({"id": sid, "html": src, "notes": notes, "title": " ".join(title.split())})
    return deck, css, slides


def font_css(prefix: str) -> str:
    def face(family, file, weights, style="normal"):
        return (f"@font-face{{font-family:'{family}';src:url({prefix}/{file}) format('woff2');"
                f"font-weight:{weights};font-style:{style};font-display:swap}}")
    return "\n".join([
        face("Inter", "inter-latin-wght-normal.woff2", "100 900"),
        face("Inter", "inter-latin-wght-italic.woff2", "100 900", "italic"),
        face("Space Grotesk", "space-grotesk-latin-wght-normal.woff2", "300 700"),
        face("JetBrains Mono", "jetbrains-mono-latin-wght-normal.woff2", "100 800"),
    ])


SECTION_BASE = (f"section{{width:{W}px;height:{H}px;box-sizing:border-box;position:relative;overflow:hidden}}"
                "section aside{display:none}")


def slug_name(lesson: Path, deck) -> str:
    return f"{lesson.name}-" + re.sub(r"[^a-z0-9]+", "-", deck["title"].split("·")[-1].lower()).strip("-")


# ---------- outputs ----------

def build_site(lesson: Path):
    deck, css, slides = load(lesson)
    name = slug_name(lesson, deck)
    rel_fonts = os.path.relpath(FONTS, lesson)
    sections = "\n".join(s["html"] for s in slides)
    notes = json.dumps([{"title": s["title"], "notes": s["notes"]} for s in slides])
    page = VIEWER.format(title=html.escape(deck["title"]), fonts=font_css(rel_fonts), css=css, base=SECTION_BASE,
                         sections=sections, notes=notes, pdf=f"{name}.pdf", video=f"{name}.mp4", w=W, h=H)
    (lesson / "index.html").write_text(page)
    print("site  ->", lesson / "index.html")
    readme = lesson / "README.md"
    if readme.exists():  # keep the transcript in step with the narration
        text = readme.read_text()
        head = text.split("## Transcript")[0] if "## Transcript" in text else text.rstrip() + "\n\n"
        items = "\n".join(f"{n}. **{s['title']}.** {s['notes']}" for n, s in enumerate(slides, 1))
        readme.write_text(head + "## Transcript\n\n" + items + "\n")


def print_html(lesson: Path, frozen: bool) -> str:
    deck, css, slides = load(lesson)
    extra = "*{animation:none!important;transition:none!important}" if frozen else ""
    return (f"<!doctype html><html><head><meta charset='utf-8'><style>{font_css(FONTS.as_uri())}"
            f"html,body{{margin:0;background:#13202F}}{css}{SECTION_BASE}{extra}"
            f"@page{{size:{W}px {H}px;margin:0}}section{{break-after:page}}</style></head>"
            f"<body>{''.join(s['html'] for s in slides)}</body></html>")


def browser(p):
    exe = os.environ.get("CHROME_PATH")
    if exe:
        return p.chromium.launch(executable_path=exe)
    try:
        return p.chromium.launch(channel="chrome")
    except Exception:
        return p.chromium.launch()


def build_pdf(lesson: Path):
    from playwright.sync_api import sync_playwright
    deck, _, _ = load(lesson)
    out = lesson / f"{slug_name(lesson, deck)}.pdf"
    tmp = lesson / "dist" / "print.html"
    tmp.parent.mkdir(exist_ok=True)
    tmp.write_text(print_html(lesson, frozen=True))
    with sync_playwright() as p:
        b = browser(p)
        pg = b.new_page()
        pg.goto(tmp.as_uri())
        pg.evaluate("document.fonts.ready")
        pg.pdf(path=str(out), width=f"{W}px", height=f"{H}px", print_background=True, prefer_css_page_size=True)
        b.close()
    print("pdf   ->", out)


def build_frames(lesson: Path):
    from playwright.sync_api import sync_playwright
    _, _, slides = load(lesson)
    frames = lesson / "dist" / "frames"
    shutil.rmtree(frames, ignore_errors=True)
    frames.mkdir(parents=True)
    tmp = lesson / "dist" / "print.html"
    tmp.write_text(print_html(lesson, frozen=True))
    with sync_playwright() as p:
        b = browser(p)
        pg = b.new_page(viewport={"width": W, "height": H})
        pg.goto(tmp.as_uri())
        pg.evaluate("document.fonts.ready")
        for i, s in enumerate(slides):
            pg.locator(f"section#{s['id']}").screenshot(path=str(frames / f"{i:02d}-{s['id']}.png"))
        b.close()
    print("frames->", frames)


def fetch(name: str) -> Path:
    CACHE.mkdir(parents=True, exist_ok=True)
    dest = CACHE / name
    if not dest.exists():
        print("downloading", name, "(one time)")
        urllib.request.urlretrieve(KOKORO + name, dest.with_suffix(".part"))
        dest.with_suffix(".part").rename(dest)
    return dest


def build_audio(lesson: Path):
    import soundfile as sf
    from kokoro_onnx import Kokoro
    _, _, slides = load(lesson)
    out = lesson / "dist" / "audio"
    out.mkdir(parents=True, exist_ok=True)
    k = Kokoro(str(fetch("kokoro-v1.0.onnx")), str(fetch("voices-v1.0.bin")))
    durations = {}
    for s in slides:
        wav = out / f"{s['id']}.wav"
        stamp = out / f"{s['id']}.txt"
        if wav.exists() and stamp.exists() and stamp.read_text() == VOICE + "\n" + s["notes"]:
            durations[s["id"]] = sf.info(str(wav)).duration  # narration unchanged: reuse
        else:
            audio, sr = k.create(s["notes"], voice=VOICE, speed=1.0, lang="en-us")
            sf.write(str(wav), audio, sr)
            stamp.write_text(VOICE + "\n" + s["notes"])
            durations[s["id"]] = len(audio) / sr
        print(f"audio {s['id']}: {durations[s['id']]:.1f}s", flush=True)
    (out / "durations.json").write_text(json.dumps(durations, indent=1))


def ff(*args):
    subprocess.run(["ffmpeg", "-y", "-loglevel", "error", *map(str, args)], check=True)


def build_video(lesson: Path):
    deck, _, slides = load(lesson)
    dist = lesson / "dist"
    dur = json.loads((dist / "audio" / "durations.json").read_text())
    frames = [dist / "frames" / f"{i:02d}-{s['id']}.png" for i, s in enumerate(slides)]
    scenes = dist / "scenes"
    shutil.rmtree(scenes, ignore_errors=True)
    scenes.mkdir()
    enc = ["-c:v", "libx264", "-preset", "veryfast", "-crf", "26", "-tune", "stillimage", "-pix_fmt", "yuv420p", "-r", FPS]
    lens = []
    for i, s in enumerate(slides):
        last = i == len(slides) - 1
        d = round(LEAD + dur[s["id"]] + TAIL + (END_HOLD if last else 0), 3)
        lens.append(d)
        fade_in = ",fade=t=in:st=0:d=0.8" if i == 0 else ""
        tmp, out = scenes / f"{i:02d}.tmp.mp4", scenes / f"{i:02d}.mp4"
        if last:
            ff("-framerate", FPS, "-i", frames[i], "-vf",
               f"format=yuv420p,loop=-1:1,trim=duration={d}{fade_in},fade=t=out:st={d - 1}:d=1", *enc, tmp)
        else:  # the cross-fade into the next slide lives inside this scene's file
            fc = (f"[0]format=yuv420p,loop=-1:1,trim=duration={d}{fade_in}[a];"
                  f"[1]format=yuv420p,loop=-1:1,trim=duration={XFADE}[b];"
                  f"[a][b]xfade=transition=fade:duration={XFADE}:offset={d - XFADE}[v]")
            ff("-framerate", FPS, "-i", frames[i], "-framerate", FPS, "-i", frames[i + 1],
               "-filter_complex", fc, "-map", "[v]", "-t", d, *enc, tmp)
        tmp.rename(out)
    (scenes / "list.txt").write_text("".join(f"file '{i:02d}.mp4'\n" for i in range(len(slides))))
    ff("-f", "concat", "-safe", "0", "-i", scenes / "list.txt", "-c", "copy", dist / "video_only.mp4")
    inputs, parts = [], []
    for i, s in enumerate(slides):
        inputs += ["-i", dist / "audio" / f"{s['id']}.wav"]
        parts.append(f"[{i}]aresample=48000,adelay={int(LEAD * 1000)}:all=1,apad,atrim=duration={lens[i]}[a{i}]")
    fc = ";".join(parts) + ";" + "".join(f"[a{i}]" for i in range(len(slides))) + f"concat=n={len(slides)}:v=0:a=1[out]"
    ff(*inputs, "-filter_complex", fc, "-map", "[out]", "-c:a", "pcm_s16le", dist / "narration.wav")
    out = dist / f"{slug_name(lesson, deck)}.mp4"
    ff("-i", dist / "video_only.mp4", "-i", dist / "narration.wav", "-map", "0:v", "-map", "1:a", "-c:v", "copy",
       "-af", "loudnorm=I=-18:TP=-1.5:LRA=11", "-ar", 48000, "-ac", 1, "-c:a", "aac", "-b:a", "64k",
       "-movflags", "+faststart", out)
    shutil.copy(out, lesson / out.name)  # beside index.html for local viewing; ignored by git
    print(f"video -> {out} ({out.stat().st_size / 1e6:.1f} MB, {sum(lens) / 60:.1f} min)")


def publish(lesson: Path):
    deck, _, _ = load(lesson)
    name = f"{slug_name(lesson, deck)}.mp4"
    video = next((v for v in (lesson / "dist" / name, lesson / name) if v.exists()), None)
    if video is None:
        sys.exit(f"no {name} in {lesson / 'dist'} or {lesson}; run the 'video' step first")
    if subprocess.run(["gh", "release", "view", RELEASE_TAG], capture_output=True).returncode != 0:
        subprocess.run(["gh", "release", "create", RELEASE_TAG, "--title", "Lesson media",
                        "--notes", "Videos for docs/lessons. Rebuilt with docs/lessons/tools/build_lesson.py."], check=True)
    subprocess.run(["gh", "release", "upload", RELEASE_TAG, str(video), "--clobber"], check=True)
    print("published", video.name, "to release", RELEASE_TAG)
    subprocess.run(["gh", "workflow", "run", "lessons.yml"], check=False)  # redeploy Pages with the new video
    print("started the lessons workflow to redeploy the site")


STEPS = {"site": build_site, "pdf": build_pdf, "frames": build_frames, "audio": build_audio,
         "video": build_video, "publish": publish}

VIEWER = """<!doctype html>
<html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>{title}</title>
<!-- Generated by docs/lessons/tools/build_lesson.py from slides/. Edit the slides, not this file. -->
<style>
{fonts}
{css}
{base}
html,body{{margin:0;height:100%;background:#0B141F;color:#F5F3EE;font-family:'Inter',Arial,sans-serif}}
.bar{{position:fixed;inset:0 0 auto 0;height:56px;display:flex;align-items:center;gap:12px;padding:0 20px;background:#0B141F;z-index:2;font-size:15px}}
.bar .t{{font-family:'Space Grotesk',Arial,sans-serif;font-weight:600;font-size:17px;margin-right:auto;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}}
.bar a,.bar button{{color:#F5F3EE;background:#1C2D40;border:1px solid #2E4359;border-radius:8px;padding:8px 12px;font:inherit;text-decoration:none;cursor:pointer}}
.bar a:hover,.bar button:hover{{border-color:#F0B44C}}
.count{{color:#B9C6D3;min-width:64px;text-align:center}}
.stage{{position:fixed;inset:56px 0 0 0;display:flex;align-items:center;justify-content:center;overflow:hidden}}
.stage.with-notes{{bottom:180px}}
.deck{{width:{w}px;height:{h}px;flex:none;transform-origin:center;box-shadow:0 8px 40px rgba(0,0,0,.5)}}
.deck>section{{display:none}}
.deck>section.on{{display:flex}}
.notes{{position:fixed;inset:auto 0 0 0;height:180px;box-sizing:border-box;padding:16px 24px;background:#13202F;border-top:1px solid #2E4359;overflow:auto;font-size:17px;line-height:1.5;color:#B9C6D3;display:none}}
.notes.on{{display:block}}
.video{{position:fixed;inset:0;background:rgba(5,10,16,.92);display:none;align-items:center;justify-content:center;z-index:3}}
.video.on{{display:flex}}
.video video{{max-width:92vw;max-height:84vh;border-radius:8px}}
.video button{{position:absolute;top:16px;right:20px}}
.nav{{position:fixed;top:56px;bottom:0;width:18%;z-index:1;cursor:pointer}}
.nav.prev{{left:0}} .nav.next{{right:0}}
.bar a,.bar button{{white-space:nowrap}}
@media (max-width:720px){{.bar .t,#fs{{display:none}}.bar{{gap:6px;padding:0 8px;font-size:14px;justify-content:center}}.bar a,.bar button{{padding:6px 9px}}.count{{min-width:48px}}}}
</style></head>
<body>
<div class="bar">
  <span class="t">{title}</span>
  <button id="watch" hidden>▶ Watch video</button>
  <a href="{pdf}">PDF</a>
  <button id="notesBtn" title="N">Notes</button>
  <button id="prev" aria-label="Previous slide">←</button><span class="count" id="count"></span><button id="next" aria-label="Next slide">→</button>
  <button id="fs" title="F">Full screen</button>
</div>
<div class="stage" id="stage"><div class="deck" id="deck">
{sections}
</div></div>
<div class="nav prev" id="navPrev"></div><div class="nav next" id="navNext"></div>
<div class="notes" id="notes" aria-live="polite"></div>
<div class="video" id="video"><video id="vid" controls preload="none" src="{video}"></video><button id="closeVid">Close</button></div>
<script>
const NOTES={notes};
const S=[...document.querySelectorAll('#deck>section')];
let i=Math.max(0,Math.min(S.length-1,(parseInt(location.hash.slice(1))||1)-1));
const $=id=>document.getElementById(id);
function fit(){{const st=$('stage').getBoundingClientRect();const k=Math.min(st.width/{w},st.height/{h})*0.96;$('deck').style.transform='scale('+k+')';}}
function show(n){{i=Math.max(0,Math.min(S.length-1,n));S.forEach((s,j)=>s.classList.toggle('on',j===i));
 $('count').textContent=(i+1)+' / '+S.length;$('notes').textContent=NOTES[i].notes;history.replaceState(null,'','#'+(i+1));document.title=NOTES[i].title+' · {title}';}}
function notes(){{$('notes').classList.toggle('on');$('stage').classList.toggle('with-notes');fit();}}
$('prev').onclick=$('navPrev').onclick=()=>show(i-1);
$('next').onclick=$('navNext').onclick=()=>show(i+1);
$('notesBtn').onclick=notes;
$('fs').onclick=()=>document.fullscreenElement?document.exitFullscreen():document.documentElement.requestFullscreen();
$('watch').onclick=()=>{{$('video').classList.add('on');$('vid').play();}};
$('closeVid').onclick=()=>{{$('vid').pause();$('video').classList.remove('on');}};
document.addEventListener('keydown',e=>{{if($('video').classList.contains('on')){{if(e.key==='Escape')$('closeVid').onclick();return;}}
 if(['ArrowRight','PageDown',' '].includes(e.key)){{e.preventDefault();show(i+1);}}
 else if(['ArrowLeft','PageUp'].includes(e.key))show(i-1);
 else if(e.key==='Home')show(0);else if(e.key==='End')show(S.length-1);
 else if(e.key==='n'||e.key==='N')notes();else if(e.key==='f'||e.key==='F')$('fs').onclick();}});
let x0=null;document.addEventListener('touchstart',e=>x0=e.touches[0].clientX);
document.addEventListener('touchend',e=>{{if(x0===null)return;const dx=e.changedTouches[0].clientX-x0;if(Math.abs(dx)>40)show(i+(dx<0?1:-1));x0=null;}});
fetch('{video}',{{method:'HEAD'}}).then(r=>{{if(r.ok)$('watch').hidden=false;}}).catch(()=>{{}});
addEventListener('resize',fit);fit();show(i);
</script>
</body></html>
"""

if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    lesson = Path(sys.argv[1]).resolve()
    steps = sys.argv[2:] or ["site", "pdf"]
    if steps == ["all"]:
        steps = ["site", "pdf", "frames", "audio", "video"]
    for step in steps:
        if step not in STEPS:
            sys.exit(f"unknown step {step!r}; choose from {', '.join(STEPS)} or all")
        STEPS[step](lesson)

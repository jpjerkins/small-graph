# Lessons

small-graph is also a teaching repo. Lessons follow two tracks that share one vocabulary:

- **Factory engineering:** the machine. How the engine runs Jobs, how Runners wrap agents, how the Journal and run store work, and how resources are governed.
- **Graph engineering:** what runs on the machine. Writing Intents and Action prompts, composing Flows, and designing routing policies and recovery paths.

The runnable code-change Flows build from verification to publication, worktree isolation, and recovery. See the [teaching goal](../teaching-goal.md) for what each example introduces and how the sequence evolves.

Slides site: <https://jpjerkins.github.io/small-graph/>

| # | Lesson | Track | Slides | Video |
| --- | --- | --- | --- | --- |
| 0 | [The small factory: core concepts](lesson-0/) | Both | [view](https://jpjerkins.github.io/small-graph/lesson-0/) · [PDF](lesson-0/lesson-0-small-factory-core-concepts.pdf) | [watch](lesson-0/README.md#watch) |

## Layout

```
docs/lessons/
  assets/fonts/          Inter, Space Grotesk, JetBrains Mono (SIL OFL 1.1; licences beside them)
  tools/build_lesson.py  builds every output below from a lesson's slides/
  lesson-N/
    slides/              the source: deck.json (order, title), deck.css, slides/<id>.html
    index.html           slide viewer (generated, committed, served by GitHub Pages)
    lesson-N-*.pdf       slides as PDF (generated, committed)
    dist/                frames, narration and the video (generated, not committed)
```

Each slide's `<aside>` is its speaker notes **and** its narration, so the transcript, viewer notes and video can't drift apart. Edit the slides, never the generated files.

## Build a lesson

Needs Python 3.10+, `ffmpeg`, and Google Chrome (or `playwright install chromium`).

```sh
python3 -m pip install -r docs/lessons/tools/requirements.txt

python3 docs/lessons/tools/build_lesson.py docs/lessons/lesson-0              # viewer + PDF (seconds)
python3 docs/lessons/tools/build_lesson.py docs/lessons/lesson-0 all          # + narration and video
python3 docs/lessons/tools/build_lesson.py docs/lessons/lesson-0 publish      # upload video, redeploy site
```

- **Narration** uses the open [Kokoro](https://github.com/thewh1teagle/kokoro-onnx) text-to-speech model. The first `audio` step downloads it (about 350 MB) to `~/.cache/small-graph-lessons`. Only slides whose narration changed are spoken again. Pick another voice with `LESSON_VOICE=am_michael`.
- **Video** is one still per slide, held for its narration, with a short cross-fade. It stays under 10 MB, the limit for an inline video in a README on a free GitHub plan.
- **Chrome:** set `CHROME_PATH` if the build can't find it.

## Publish

The video is kept out of git history; every re-render would otherwise add another copy. It lives in the GitHub Release tagged `lessons`.

1. **Once:** in the repo's *Settings › Pages*, set *Source* to **GitHub Actions**, and install the workflow:
   `mkdir -p .github/workflows && git mv docs/lessons/tools/lessons.yml .github/workflows/lessons.yml` (or `mv` if it isn't committed yet).
2. Commit and push the lesson's `slides/`, `index.html` and PDF. The [lessons workflow](../../.github/workflows/lessons.yml) deploys `docs/lessons` to Pages.
3. Run the `publish` step (needs the `gh` CLI, logged in). It uploads the video to the `lessons` Release and reruns the workflow, which copies the video into the site so **Watch video** appears.
4. For an inline player on GitHub itself, edit the lesson's `README.md` on github.com and drag the video onto the marked line.

"""Record a session to GIF (Pillow) or MP4/WebM (imageio-ffmpeg)."""
from __future__ import annotations

import io
import time
from pathlib import Path
from typing import Sequence

from PIL import Image


class Recorder:
    """Collect frames and write an animated GIF or a video file on ``save()``."""

    def __init__(
        self,
        path: str | Path,
        *,
        width: int = 480,
        fps: float = 12.0,
        max_frames: int = 4000,
        stride: int = 1,
        gif_colors: int = 96,
    ):
        self.path = Path(path)
        self.width = int(width)
        self.fps = float(fps)
        self.max_frames = int(max_frames)
        self.stride = max(1, int(stride))
        self.gif_colors = int(gif_colors)
        self.frames: list[Image.Image] = []
        self.stamps: list[float] = []
        self._size: tuple[int, int] | None = None
        self._t0 = time.perf_counter()
        self._seen = 0

    # -- collecting ---------------------------------------------------------
    def add(self, jpeg: bytes, obs: object | None = None) -> None:
        self._seen += 1
        if (self._seen - 1) % self.stride:
            return
        if len(self.frames) >= self.max_frames:
            return
        img = Image.open(io.BytesIO(jpeg)).convert("RGB")
        if self._size is None:
            ratio = self.width / img.width if img.width > self.width else 1.0
            self._size = (max(1, int(img.width * ratio)), max(1, int(img.height * ratio)))
        if img.size != self._size:
            img = img.resize(self._size)
        self.frames.append(img)
        self.stamps.append(time.perf_counter() - self._t0)

    def add_image(self, img: Image.Image) -> None:
        buf = io.BytesIO()
        img.convert("RGB").save(buf, format="JPEG", quality=85)
        self.add(buf.getvalue())

    # -- writing ------------------------------------------------------------
    def save(self, path: str | Path | None = None, fps: float | None = None) -> Path:
        target = Path(path) if path else self.path
        target.parent.mkdir(parents=True, exist_ok=True)
        if not self.frames:
            raise ValueError("no frames recorded")
        rate = float(fps or self._measured_fps())
        suffix = target.suffix.lower()
        if suffix == ".gif":
            self._save_gif(target, rate)
        elif suffix in (".mp4", ".webm", ".mkv", ".mov"):
            self._save_video(target, rate)
        else:
            raise ValueError(f"unsupported recording format {suffix!r} (use .gif, .mp4 or .webm)")
        return target

    def _measured_fps(self) -> float:
        if len(self.stamps) < 2:
            return self.fps
        span = self.stamps[-1] - self.stamps[0]
        if span <= 0:
            return self.fps
        return (len(self.stamps) - 1) / span

    def _durations(self, rate: float) -> list[int]:
        default = int(1000 / max(rate, 1.0))
        if len(self.stamps) < 2:
            return [default] * len(self.frames)
        out: list[int] = []
        for i in range(len(self.frames)):
            if i + 1 < len(self.stamps):
                gap = self.stamps[i + 1] - self.stamps[i]
            else:
                gap = self.stamps[i] - self.stamps[i - 1]
            out.append(int(min(max(gap * 1000, 20), 1000)))
        return out or [default]

    def _save_gif(self, target: Path, rate: float) -> None:
        durations = self._durations(rate)
        frames = self.frames
        if self.gif_colors and self.gif_colors < 256:
            frames = [
                f.convert("P", palette=Image.Palette.ADAPTIVE, colors=self.gif_colors,
                          dither=Image.Dither.NONE)
                for f in self.frames
            ]
        frames[0].save(
            target,
            save_all=True,
            append_images=frames[1:],
            duration=durations,
            loop=0,
            optimize=True,
        )

    def _save_video(self, target: Path, rate: float) -> None:
        import imageio_ffmpeg

        w, h = self.frames[0].size
        writer = imageio_ffmpeg.write_frames(
            str(target),
            (w, h),
            fps=rate,
            codec="libx264" if target.suffix.lower() in (".mp4", ".mov") else "libvpx",
            pix_fmt_in="rgb24",
            pix_fmt_out="yuv420p",
            macro_block_size=16,
            quality=8,
        )
        writer.send(None)
        try:
            for frame in self.frames:
                writer.send(frame.tobytes())
        finally:
            writer.close()

    # -- misc ---------------------------------------------------------------
    def __len__(self) -> int:
        return len(self.frames)

    def __repr__(self) -> str:  # pragma: no cover
        return f"Recorder(path={self.path!r}, frames={len(self.frames)})"


def save_frames(frames: Sequence[Image.Image], path: str | Path, *, fps: float = 12.0) -> Path:
    """Convenience: write an already-collected frame list to a file."""
    rec = Recorder(path, fps=fps)
    for frame in frames:
        rec.add_image(frame)
    return rec.save()

from pathlib import Path
from PIL import Image, ImageOps, ImageDraw
import sys


source = Path(sys.argv[1])
target = Path(sys.argv[2])
target.mkdir(parents=True, exist_ok=True)
paths = sorted(source.glob("page-*.png"))
for group_index in range(0, len(paths), 4):
    group = paths[group_index:group_index + 4]
    thumbs = []
    for path in group:
        image = Image.open(path).convert("RGB")
        width = 620
        height = round(image.height * width / image.width)
        image = image.resize((width, height), Image.Resampling.LANCZOS)
        canvas = Image.new("RGB", (width + 20, height + 45), "white")
        canvas.paste(image, (10, 35))
        draw = ImageDraw.Draw(canvas)
        draw.text((10, 8), path.stem, fill="black")
        thumbs.append(ImageOps.expand(canvas, border=1, fill="#999999"))
    sheet = Image.new("RGB", (max(i.width for i in thumbs), sum(i.height for i in thumbs) + 20 * (len(thumbs) - 1)), "#DDDDDD")
    y = 0
    for image in thumbs:
        sheet.paste(image, (0, y))
        y += image.height + 20
    sheet.save(target / f"sheet-{group_index // 4 + 1}.png")

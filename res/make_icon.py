from pathlib import Path
from io import BytesIO
import cairosvg
from PIL import Image
root = Path(__file__).resolve().parent
image = Image.open(BytesIO(cairosvg.svg2png(url=str(root / "relay.svg"), output_width=1024, output_height=1024))).convert("RGBA").resize((256, 256), Image.Resampling.LANCZOS)
image.save(root / "app.ico", sizes=[(n,n) for n in (16,24,32,48,64,128,256)])
image.save(root / "relay.png")

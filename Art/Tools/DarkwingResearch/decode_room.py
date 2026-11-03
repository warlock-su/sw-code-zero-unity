#!/usr/bin/env python3
"""Darkwing Duck (USA) level room decoder.

Decodes the room geometry format reverse-engineered from the ROM (full spec:
Art/Research/DarkwingDuck/docs/level_format.xhtml).

Verified against probe_m1_enter (world 0 / bridge, start cell $33):
  room 0x01 tiles  vs captured nametable $2000 rows 0-29 : 960/960 = 100%
  room 0x01 attrs  vs captured attribute table $23C0-$23FF:  64/64 = 100%

Usage:
  python decode_room.py --world 0 --grid                 # dump layout grid+flags
  python decode_room.py --world 0 --cell 0x01            # macrotiles/metatiles/types
  python decode_room.py --world 0 --cell 0x01 --tiles    # + 32x32 tile ids
  python decode_room.py --world 0 --cell 0x01 --verify   # vs probe nametable
"""
import argparse
import os
import sys

ROM_PATH = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                        "..", "..", "Darkwing Duck (USA).nes")
_PRG = None


def prg():
    global _PRG
    if _PRG is None:
        with open(ROM_PATH, "rb") as f:
            _PRG = f.read()[0x10:]
    return _PRG


def bank(i):
    return prg()[i * 0x4000:(i + 1) * 0x4000]


class World:
    """Mission/world descriptor (loaded by $DD57, bank 7 tables)."""

    def __init__(self, wid):
        b7 = bank(7)
        self.id = wid
        self.set_bank = b7[0x1EAA + wid]        # $DEAA[X] -> $36: metatile bank
        self.start_cell = b7[0x1EB9 + wid]      # $DEB9[X] -> $22/$23 start cell
        self.start_row = b7[0x1EC8 + wid]       # $DEC8[X] -> $FB start grid row
        self.row_width = b7[0x1ED7 + wid] + 1   # $DED7[X] -> $2C; $2E = width
        self.chr_bg = b7[0x1EF5 + wid]          # $DEF5[X] bg CHR bank
        self.music = b7[0x1F04 + wid]           # $DF04[X]
        self.top_row = b7[0x1F41 + wid]         # $DF41[X] -> $2D highest row
        gp = b7[0x1F50 + wid] | b7[0x1F60 + wid] << 8   # $32/$33 grid pointer
        fp = b7[0x1F70 + wid] | b7[0x1F80 + wid] << 8   # $34/$35 flag pointer
        self.grid_ptr = gp
        self.flag_ptr = fp
        self.grid_base = gp - 0xC000            # offset inside bank 7
        self.flag_base = fp - 0xC000
        n = 4 * self.row_width
        self.grid = b7[self.grid_base:self.grid_base + n]
        self.flags = b7[self.flag_base:self.flag_base + n]

    def room_at(self, row, col):
        return self.grid[row * self.row_width + col]

    def index(self, row, col):
        return row * self.row_width + col


def room_bank(world):
    """PRG bank holding the 64-byte room blocks ($EAD7)."""
    return 1 if world.set_bank >= 6 else 0


def macrotile_table(world):
    """256 entries x 4 metatile ids, set bank offset 0x36E0 ($B6E0)."""
    b = bank(world.set_bank)
    return b[0x36E0:0x36E0 + 1024]


def metatile_tables(world):
    """(tl, tr, bl, br, type) 256-entry arrays, set bank.

    0x3AE0/0x3BE0/0x3CE0/0x3DE0: tile id of each metatile quadrant.
    0x3EE0: byte = (collision_type << 4) | bg_palette.
    """
    b = bank(world.set_bank)
    return (b[0x3AE0:0x3AE0 + 256], b[0x3BE0:0x3BE0 + 256],
            b[0x3CE0:0x3CE0 + 256], b[0x3DE0:0x3DE0 + 256],
            b[0x3EE0:0x3EE0 + 256])


def decode_room(world, cell):
    """Return (macrotiles 8x8, metatiles 16x16, tiles 32x32, types 16x16).

    Room block: 64 bytes at PRG bank room_bank(world), offset (cell-1)*64.
    Byte i = macrotile (i//8, i%8); each macrotile = 2x2 metatiles (32x32 px),
    each metatile = 2x2 tiles (16x16 px). Room = 256x256 px.
    """
    b = bank(room_bank(world))
    off = (cell - 1) * 64
    room = b[off:off + 64]
    if len(room) != 64:
        raise ValueError(f"room {cell:#04x} out of range")
    mt_tbl = macrotile_table(world)
    tl, tr, bl, br, ty = metatile_tables(world)
    met = [[0] * 16 for _ in range(16)]
    tiles = [[0] * 32 for _ in range(32)]
    typ = [[0] * 16 for _ in range(16)]
    pal = [[0] * 16 for _ in range(16)]
    for mr in range(8):
        for mc in range(8):
            m = room[mr * 8 + mc]
            for q in range(4):            # 0=TL 1=TR 2=BL 3=BR
                mid = mt_tbl[m * 4 + q]
                qr, qc = divmod(q, 2)
                r, c = mr * 2 + qr, mc * 2 + qc
                met[r][c] = mid
                typ[r][c] = ty[mid] >> 4          # collision type 0-15
                pal[r][c] = ty[mid] & 3           # bg palette 0-3
                tiles[r * 2][c * 2] = tl[mid]
                tiles[r * 2][c * 2 + 1] = tr[mid]
                tiles[r * 2 + 1][c * 2] = bl[mid]
                tiles[r * 2 + 1][c * 2 + 1] = br[mid]
    return room, met, tiles, typ, pal


def attr_bytes(world, cell):
    """64 PPU attribute bytes ($23C0 image) for a room."""
    _, _, _, _, pal = decode_room(world, cell)
    out = []
    for ar in range(8):
        for ac in range(8):
            v = (pal[ar * 2][ac * 2]
                 | pal[ar * 2][ac * 2 + 1] << 2
                 | pal[ar * 2 + 1][ac * 2] << 4
                 | pal[ar * 2 + 1][ac * 2 + 1] << 6)
            out.append(v)
    return out


def render(room, met, typ, pal):
    print("macrotiles 8x8:")
    for r in range(8):
        print("  " + " ".join(f"{v:02X}" for v in room[r * 8:r * 8 + 8]))
    print("metatile ids 16x16:")
    for r in range(16):
        print("  " + " ".join(f"{v:02X}" for v in met[r]))
    print("collision types 16x16 (0=air 1=one-way 2=solid 3=wall 4=spike "
          "5=door 7/8=ledge):")
    for r in range(16):
        print("  " + " ".join(f"{v:X}" for v in typ[r]))
    print("bg palette 16x16:")
    for r in range(16):
        print("  " + " ".join(f"{v}" for v in pal[r]))


def render_tiles(tiles):
    print("tile ids 32x32:")
    for r in range(32):
        print("  " + " ".join(f"{v:02X}" for v in tiles[r]))


def load_probe_nametable(path, frame=660):
    import struct
    data = open(path, "rb").read()
    rec = 4100
    n = len(data) // rec
    tags = [struct.unpack_from("<I", data, i * rec)[0] for i in range(n)]
    i = min(range(n), key=lambda k: abs(tags[k] - frame))
    off = i * rec
    return tags[i], data[off + 4:off + 4 + 4096]


def verify(world, cell, frame=660):
    probe = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                         "..", "..", "Research", "DarkwingDuck", "reference",
                         "probe_m1_enter", "vram_frames.bin")
    tag, nt = load_probe_nametable(probe, frame)
    _, _, tiles, _, _ = decode_room(world, cell)
    p0 = nt[:0x400]
    ok = sum(1 for r in range(30) for c in range(32)
             if tiles[r][c] == p0[r * 32 + c])
    pa = nt[0x3C0:0x400]
    ab = attr_bytes(world, cell)
    oka = sum(1 for i in range(64) if ab[i] == pa[i])
    print(f"room {cell:02X} vs nametable frame {tag}: tiles {ok}/960 "
          f"({100.0 * ok / 960:.1f}%), attrs {oka}/64")
    return ok, oka


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--world", type=lambda x: int(x, 0), default=0)
    ap.add_argument("--cell", type=lambda x: int(x, 0), default=None,
                    help="room id (grid byte value)")
    ap.add_argument("--row", type=lambda x: int(x, 0), default=None)
    ap.add_argument("--col", type=lambda x: int(x, 0), default=None)
    ap.add_argument("--grid", action="store_true", help="dump layout grid")
    ap.add_argument("--tiles", action="store_true", help="render 32x32 tiles")
    ap.add_argument("--verify", action="store_true",
                    help="compare with probe_m1_enter capture")
    ap.add_argument("--native-output", help="Export editable Unity environment data/art for the selected world")
    args = ap.parse_args()
    if args.native_output:
        export_native(args.world, args.native_output)
        return
    w = World(args.world)
    rb = room_bank(w)
    print(f"world {w.id}: set bank ${w.set_bank:02X}, room bank ${rb:02X}, "
          f"grid ${w.grid_ptr:04X} (flags ${w.flag_ptr:04X}), row width "
          f"{w.row_width}, start cell ${w.start_cell:02X} = row "
          f"{w.start_cell // w.row_width} col {w.start_cell % w.row_width}, "
          f"start row {w.start_row}, top row {w.top_row}")
    if args.grid:
        rows = 4
        for r in range(rows):
            print("  " + " ".join(f"{v:02X}" for v in
                                  w.grid[r * w.row_width:(r + 1) * w.row_width]))
        print("flags (bit6=scroll-h, bit7=?, low 5 bits=door id):")
        for r in range(rows):
            print("  " + " ".join(f"{v:02X}" for v in
                                  w.flags[r * w.row_width:(r + 1) * w.row_width]))
        return
    cell = args.cell
    if cell is None:
        idx = (w.index(args.row, args.col) if args.row is not None else
               w.start_cell)
        cell = w.grid[idx]
        print(f"grid cell ${idx:02X} -> room {cell:02X}")
    if cell == 0:
        print("empty cell (no room)")
        return
    room, met, tiles, typ, pal = decode_room(w, cell)
    render(room, met, typ, pal)
    if args.tiles:
        render_tiles(tiles)
    if args.verify:
        verify(w, cell)


def export_native(world_id, output):
    """Static environment export; collision adaptation is deliberately native Physics2D."""
    import hashlib
    import json
    import importlib.util
    from pathlib import Path
    from collections import Counter
    from PIL import Image, ImageDraw
    root = Path(__file__).resolve().parents[3]
    spec = importlib.util.spec_from_file_location("sprite_export", root / "Art/Docs/GameDesignDocument/export_sprites.py")
    sprite_export = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(sprite_export)
    rom = Path(ROM_PATH).read_bytes()
    if hashlib.sha256(rom).hexdigest() != sprite_export.EXPECTED_SHA256:
        raise ValueError("ROM identity mismatch")
    out = Path(output)
    out.mkdir(parents=True, exist_ok=True)
    w = World(world_id)
    b7 = bank(7)
    palidx = b7[0x1F04 + world_id]
    paloff = (0x35D if not palidx & 0x10 else 0x45D) + ((palidx << 4) & 255)
    palette = list(b7[paloff:paloff+16])
    _, _, _, _, types = metatile_tables(w)
    atlas = Image.new("RGBA", (256, 256))
    atlasdraw = ImageDraw.Draw(atlas)
    tile_tables = metatile_tables(w)
    chrbank = w.chr_bg & 31
    for mid in range(256):
        px, py = (mid % 16)*16, (mid // 16)*16
        slot = types[mid] & 3
        for q in range(4):
            tile = tile_tables[q][mid]
            raw = rom[0x20010 + chrbank*4096 + tile*16:0x20010 + chrbank*4096 + (tile+1)*16]
            decoded = sprite_export.decode_tile(raw)
            for y in range(8):
                for x in range(8):
                    ci = decoded[y*8+x]
                    col = palette[0 if ci == 0 else slot*4+ci] & 63
                    atlas.putpixel((px+(q%2)*8+x,py+(q//2)*8+y), (*sprite_export.NES_PALETTE[col],255))
    # The original blue fill is the shared sky, not an opaque surface. Remove it
    # before assigning art to independently moving layers, preserving black ink.
    backdrop=atlas.getpixel((8*16+8,8))[:3]
    for yy in range(atlas.height):
        for xx in range(atlas.width):
            color=atlas.getpixel((xx,yy))
            mid=(yy//16)*16+xx//16
            sky_decor=mid in (0x93,0x94,0x96,0x97,0x9B,0x9C,0x9D,0x9E)
            # Palette-zero padding around celestial/cloud cells must not move
            # as rectangular black seams. Their brown/light-blue ink is kept.
            if color[:3]==backdrop or (sky_decor and color[:3]==(0,0,0)):
                atlas.putpixel((xx,yy),(*color[:3],0))
    # Two extruded pixels protect moving Tilemaps from sampling a neighbouring
    # metatile at fractional camera offsets; content remains exactly 16x16.
    packed=Image.new("RGBA",(320,320))
    for mid in range(256):
        sx,sy=(mid%16)*16,(mid//16)*16
        dx,dy=(mid%16)*20,(mid//16)*20
        for yy in range(20):
            for xx in range(20):
                packed.putpixel((dx+xx,dy+yy),atlas.getpixel((sx+max(0,min(15,xx-2)),sy+max(0,min(15,yy-2)))))
    packed.save(out/"metatiles.png")
    # Assets use the existing artwork, with transparent background around independent props.
    def prop(mid, width=1, height=1, replacement=None):
        image=Image.new("RGBA",(width*16,height*16))
        for yy in range(height):
            for xx in range(width):
                source=mid+xx+yy*8
                cell=atlas.crop(((source%16)*16,(source//16)*16,(source%16)*16+16,(source//16)*16+16))
                image.paste(cell,(xx*16,yy*16))
        pixels=image.load()
        backdrop=atlas.getpixel((8*16+8,8))[:3]
        for yy in range(image.height):
            for xx in range(image.width):
                if pixels[xx,yy][:3] == backdrop:
                    pixels[xx,yy]=(0,0,0,0)
        return image
    prop(0x31).save(out/"platform-repeat.png")
    prop(0x10).save(out/"hook.png")
    lever=prop(0x33,2,2)
    lever.save(out/"lever-off.png")
    lever_on=lever.copy()
    for yy in range(lever.height):
        for xx in range(lever.width):
            r,g,b,a=lever_on.getpixel((xx,yy))
            if a and r>g*1.2 and r>b*1.2:lever_on.putpixel((xx,yy),(80,200,120,a))
    lever_on.save(out/"lever-on.png")
    city=Image.new("RGBA",(512,128))
    for column in range(2):
        _,met,_,_,_=decode_room(w,w.room_at(w.start_row,column))
        for yy in range(7,15):
            for xx in range(16):
                mid=met[yy][xx]
                if not (0xA0<=mid<=0xBF or mid in (0x90,0x91,0x92,0x98,0x99,0x9A)):continue
                image=atlas.crop(((mid%16)*16,(mid//16)*16,(mid%16)*16+16,(mid//16)*16+16))
                city.paste(image,(column*256+xx*16,(yy-7)*16))
    # Transparent sky makes the skyline independent of the far sky layer.
    backdrop=atlas.getpixel((8*16+8,8))[:3]
    for yy in range(city.height):
        for xx in range(city.width):
            if city.getpixel((xx,yy))[:3]==backdrop:city.putpixel((xx,yy),(0,0,0,0))
    city.save(out/"city-repeat.png")
    labelled = Image.new("RGBA", (768,1024), (45,45,45,255))
    labels = ImageDraw.Draw(labelled)
    for mid in range(256):
        tile=atlas.crop(((mid%16)*16,(mid//16)*16,(mid%16)*16+16,(mid//16)*16+16))
        labelled.paste(tile.resize((48,48),Image.Resampling.NEAREST),((mid%16)*48,(mid//16)*64))
        labels.text(((mid%16)*48,(mid//16)*64+48),f"{mid:02X}/{types[mid]>>4}",fill="white")
    labelled.save(out/"metatiles-labelled.png")
    preview = Image.new("RGBA", (w.row_width*256, 4*240), (*sprite_export.NES_PALETTE[palette[0]&63],255))
    rooms = []
    levers=[]
    hooks=[]
    counts = Counter()
    for row in range(4):
        for col in range(w.row_width):
            rid = w.room_at(row,col)
            if not rid: continue
            _, meta, _, collision, _ = decode_room(w,rid)
            for y in range(15):
                for x in range(16):
                    mid = meta[y][x]
                    counts[(collision[y][x],mid)]+=1
                    tile=atlas.crop(((mid%16)*16,(mid//16)*16,(mid%16)*16+16,(mid//16)*16+16))
                    preview.paste(tile,(col*256+x*16,row*240+y*16))
            rooms.append(dict(index=row*w.row_width+col,roomId=rid,row=row,column=col,flag=w.flags[row*w.row_width+col],metatiles=[v for line in meta[:15] for v in line],types=[v for line in collision[:15] for v in line]))
            for y in range(15):
                for x in range(16):
                    mid=meta[y][x]
                    if mid==0x33:levers.append(dict(x=col*256+x*16+16,y=row*240+y*16+16))
                    if mid in (0x10,0x18):hooks.append(dict(x=col*256+x*16+8,y=row*240+y*16+8))
    preview.save(out/"overview.png")
    data=dict(schema=1,world=world_id,romSha256=hashlib.sha256(rom).hexdigest(),pixelsPerUnit=16,roomWidth=256,roomHeight=240,gridWidth=w.row_width,gridHeight=4,palette=palette,background=list(atlas.getpixel((8*16+8,8))[:3]),start=dict(x=44,y=w.start_row*240+95),rooms=rooms,levers=levers,hooks=hooks,metatileTypes=list(types),scope="Static original world geometry. Native Unity collision and interactions; enemies and spikes excluded during authoring. Lever-created platforms are an explicit Unity adaptation, not ROM-verified runtime behavior.")
    (out/"level.json").write_text(json.dumps(data,indent=1)+"\n",encoding="utf-8")
    print(json.dumps(dict(rooms=len(rooms),chrBank=chrbank,palette=palette,types={str(t):sum(n for (ty,mid),n in counts.items() if ty==t) for t in sorted(set(ty for ty,mid in counts))},metatiles={str(t):[f'{mid:02X}:{n}' for (ty,mid),n in sorted(counts.items()) if ty==t] for t in sorted(set(ty for ty,mid in counts))})))


if __name__ == "__main__":
    sys.exit(main())

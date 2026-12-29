$ErrorActionPreference='Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$mod = Join-Path $root 'Mod/sounding'
$pack = Get-Content -Raw -Encoding UTF8 (Join-Path $mod 'manifest.json') | ConvertFrom-Json
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.IO;
public static class SoundingAtlas
{
    public static void Split(string sheet, string folder, string[] files, int[] xs, int[] ys, int width)
    {
        using (var atlas = new Bitmap(sheet))
        for (int i = 0; i < files.Length; i++)
        {
            int col = i % (xs.Length - 1), row = i / (xs.Length - 1);
            int left = xs[col+1], right = 0, top = ys[row+1], bottom = 0;
            for (int y = ys[row]; y < ys[row+1]; y++)
            for (int x = xs[col]; x < xs[col+1]; x++)
            {
                if (atlas.GetPixel(x,y).A < 100) continue;
                left = Math.Min(left,x);
                right = Math.Max(right,x);
                top = Math.Min(top,y);
                bottom = Math.Max(bottom,y);
            }
            int w = right - left + 5, h = bottom - top + 5;
            int side = Math.Max(w,h) + 12;
            int height = width == 192 ? width : (int)Math.Round(width * h / (double)w);
            using (var sprite = new Bitmap(width, height))
            using (var graph = Graphics.FromImage(sprite))
            {
                graph.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graph.PixelOffsetMode = PixelOffsetMode.Half;
                Rectangle region = new Rectangle(left-2, top-2, w, h);
                region.Intersect(Rectangle.FromLTRB(xs[col],ys[row],xs[col+1],ys[row+1]));
                using (var tile = atlas.Clone(region, PixelFormat.Format32bppArgb))
                {
                    int tw = width == 192 ? region.Width * width / side : width;
                    int th = width == 192 ? region.Height * height / side : height;
                    graph.DrawImage(tile, new Rectangle((width-tw)/2,(height-th)/2,tw,th));
                }
                sprite.Save(Path.Combine(folder,files[i]),ImageFormat.Png);
            }
        }
    }
    public static void Terrain(string sheet, string folder, string name)
    {
        using (var atlas = new Bitmap(sheet))
        for (int i = 0; i < 3; i++)
        using (var tile = new Bitmap(128,128))
        using (var graph = Graphics.FromImage(tile))
        {
            graph.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graph.DrawImage(atlas, new Rectangle(0,0,128,128), new Rectangle(20+i*345,85+i*270,475,475),GraphicsUnit.Pixel);
            tile.Save(Path.Combine(folder,name+"_"+i+".png"),ImageFormat.Png);
        }
    }
    public static void Proof(string folder, string[] icons, string[] buildings, string destination)
    {
        using (var proof = new Bitmap(960,520))
        using (var graph = Graphics.FromImage(proof))
        {
            graph.Clear(Color.FromArgb(21,32,45));
            graph.InterpolationMode = InterpolationMode.HighQualityBicubic;
            for (int i = 0; i < 16; i++)
            using (var floor = new Bitmap(Path.Combine(folder,(i<8?"fault_":"shelf_")+i%3+".png")))
            using (var sprite = new Bitmap(Path.Combine(folder,buildings[i])))
            {
                int x = (i%8)*120, y = (i/8)*120;
                graph.DrawImage(floor,x,y,120,120);
                int h = 106*sprite.Height/sprite.Width;
                graph.DrawImage(sprite,x+7,y+(120-h)/2,106,h);
            }
            for (int i = 0; i < icons.Length; i++)
            using (var icon = new Bitmap(Path.Combine(folder,icons[i])))
            {
                graph.DrawImage(icon,(i%10)*96+12,248+i/10*76,72,72);
                graph.DrawImage(icon,i*32+2,482,28,28);
            }
            proof.Save(destination,ImageFormat.Png);
        }
    }
}
"@
$icons = $pack.items.texture + $pack.fluids.texture
[SoundingAtlas]::Split("$root/Art/goods.png",$mod,$icons,@(0,235,461,686,911,1133,1374),@(0,250,465,686,909,1145),192)
[SoundingAtlas]::Split("$root/Art/machines.png",$mod,$pack.buildings.texture,@(0,309,628,939,1254),@(0,318,630,940,1254),288)
[SoundingAtlas]::Terrain("$root/Art/land.png",$mod,'fault')
[SoundingAtlas]::Terrain("$root/Art/shelf.png",$mod,'shelf')
[SoundingAtlas]::Proof($mod,$icons,$pack.buildings.texture,"$root/Art/Proof.png")

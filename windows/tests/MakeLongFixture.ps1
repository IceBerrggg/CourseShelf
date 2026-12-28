$ErrorActionPreference = "Stop"
$target = Join-Path $PSScriptRoot "..\build\test\long"
New-Item -ItemType Directory -Path $target -Force | Out-Null
Push-Location -LiteralPath $target
try {
    # The display clock and moving test pattern make ordering mistakes visible.
    ffmpeg -nostdin -v error -f lavfi -i "sine=frequency=440:sample_rate=48000" -t 60 -af 'volume=0.15' -c:a aac -b:a 80k -n tone.m4a
    if ($LASTEXITCODE -ne 0) { throw "Unable to generate fixture audio" }
    ffmpeg -nostdin -v error -f lavfi -i 'testsrc2=size=320x180:rate=2' -stream_loop -1 -i tone.m4a -vf "scale=1920:1080:flags=neighbor,drawtext=fontfile='C\:/Windows/Fonts/arial.ttf':text='LOCAL TEST  %{pts\:hms}':fontsize=72:fontcolor=white:box=1:boxcolor=black:x=100:y=80" -t 12780 -c:v libx264 -threads 6 -preset ultrafast -g 20 -crf 29 -pix_fmt yuv420p -c:a copy -movflags +faststart -n clock.mp4
    if ($LASTEXITCODE -ne 0) { throw "Unable to generate fixture video" }
    ffmpeg -nostdin -v error -i clock.mp4 -c copy -hls_time 10 -hls_list_size 0 -hls_playlist_type vod -hls_segment_filename 'part%04d.ts' -n clock.m3u8
    if ($LASTEXITCODE -ne 0) { throw "Unable to generate HLS fixture" }
} finally {
    Pop-Location
}

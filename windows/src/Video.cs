using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace CourseShelf {
    static partial class Video {
        static string Find(string exe) {
            var paths=new[]{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"FFmpeg","bin")}
                .Concat((Environment.GetEnvironmentVariable("PATH")??"").Split(';'));
            foreach(var path in paths) {
                var dir=path.Trim().Trim('"');
                if(dir.Length<3||dir[1]!=':'||dir[2]!='\\')continue;
                string file=Path.Combine(dir,exe+".exe");
                if(File.Exists(file))return file;
            }
            return null;
        }
        static string Quote(string s){return "\""+s+"\"";}
        static bool Execute(string exe,string args,CancellationToken ct,bool probe=false){
            ct.ThrowIfCancellationRequested();
            using(var p=new Process()){
                p.StartInfo=new ProcessStartInfo(exe,args){UseShellExecute=false,CreateNoWindow=true,
                    RedirectStandardError=true,RedirectStandardOutput=true};
                p.Start();
                p.BeginErrorReadLine();
                var output=p.StandardOutput.ReadToEndAsync();
                using(ct.Register(()=>{try{if(!p.HasExited)p.Kill();}catch(InvalidOperationException){}})){
                    p.WaitForExit();
                }
                ct.ThrowIfCancellationRequested();
                return p.ExitCode==0&&(!probe||output.Result.Trim()=="video");
            }
        }
        public static void CheckTools(){
            if(Find("ffmpeg")==null||Find("ffprobe")==null)throw new IOException("视频保存需要安装 FFmpeg 和 ffprobe。");
        }
        public static void FinalizeRecording(string input,string output,double expected,int speed,CancellationToken ct){
            string common="-nostdin -hide_banner -loglevel error -n -protocol_whitelist file -f matroska -itsscale:v "+speed+" -i "+Quote(input)+" -map 0:V:0 -map 0:a:0 -c:a aac -b:a 128k ";
            // With pitch correction disabled the Opus samples are sped up too.
            // Stretch video timestamps while copying H.264, and resample audio to restore pitch.
            if(speed>1)common+="-af asetrate="+(48000/speed)+",aresample=48000,asetpts=N/SR/TB ";
            string end=" -movflags +faststart -f mp4 "+Quote(output);
            if(!Execute(Find("ffmpeg"),common+"-c:v copy"+end,ct)){
                Folder.Discard(output);
                if(!Execute(Find("ffmpeg"),common+"-c:v libx264 -pix_fmt yuv420p -preset veryfast -crf 19"+end,ct))throw new IOException("录制文件无法转换为 MP4。");
            }
            VerifyTracks(output,expected,ct);
        }
        public static void RemuxTs(string input,string output,double expected,CancellationToken ct){
            string args="-nostdin -hide_banner -loglevel error -xerror -n -protocol_whitelist file -f mpegts -i "+Quote(input)
                +" -map 0:V:0 -map 0:a:0 -c copy -map_metadata -1 -movflags +faststart -f mp4 "+Quote(output);
            if(!Execute(Find("ffmpeg"),args,ct))throw new IOException("分片无法无损封装成 MP4。");
            VerifyTracks(output,expected,ct);
        }
#if TEST
        public static void Part(string src,string dst,double length,int rate,CancellationToken ct){
            string secs=length.ToString("0.000",System.Globalization.CultureInfo.InvariantCulture);
            string args="-nostdin -loglevel error -n -protocol_whitelist file -f matroska -itsscale:v "+rate+" -i "+Quote(src)
                +" -map 0:V:0 -map 0:a:0 -c:v copy -c:a aac -b:a 96k -af asetrate="+(48000/rate)+",aresample=48000,asetpts=N/SR/TB -t "+secs+" -f mp4 "+Quote(dst);
            if(!Execute(Find("ffmpeg"),args,ct))throw new IOException("片段转换失败");
            VerifyTracks(dst,length,ct);
        }
        public static void Combine(string list,string dst,double expected,CancellationToken ct){
            string args="-nostdin -loglevel error -n -protocol_whitelist file -f concat -safe 1 -i "+Quote(list)
                +" -map 0:V:0 -map 0:a:0 -c copy -movflags +faststart -f mp4 "+Quote(dst);
            if(!Execute(Find("ffmpeg"),args,ct))throw new IOException("合并失败");
            VerifyTracks(dst,expected,ct);
        }
#endif
        static void VerifyTracks(string output,double expected,CancellationToken ct){
            CheckMp4(output,ct);
            using(var p=Process.Start(new ProcessStartInfo(Find("ffprobe"),"-v error -show_entries stream=codec_type,duration -of csv=p=0 "+Quote(output)){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true})){
                var lines=p.StandardOutput.ReadToEnd().Trim().Split('\n');
                p.WaitForExit();
                foreach(var track in new[]{"video","audio"}){
                    double duration;
                    string value=lines.FirstOrDefault(l=>l.StartsWith(track+","));
                    if(value==null||!double.TryParse(value.Split(',')[1],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out duration)
                        ||double.IsNaN(duration)||duration<0.3||Math.Abs(expected-duration)>Math.Max(2.5,expected*.005))
                        throw new IOException("音视频轨时长不符，未标为完整视频。");
                }
            }
        }
        static void CheckMp4(string path,CancellationToken ct) {
            Folder.Verify(path,"video.mp4");
            string probe=Find("ffprobe");
            if(probe!=null&&!Execute(probe,"-v error -protocol_whitelist file -f mov -select_streams V:0 -show_entries stream=codec_type -of csv=p=0 "+Quote(path),ct,true))
                throw new IOException("文件中没有可识别的 MP4 视频轨道。");
        }
        public static string Prepare(Folder dest,string path,string name,CancellationToken ct){
            Folder.Verify(path,name);
            if(Path.GetExtension(name).Equals(".mp4",StringComparison.OrdinalIgnoreCase)){
                CheckMp4(path,ct);return path;
            }
            string exe=Find("ffmpeg");
            if(exe==null)throw new IOException("缺少 FFmpeg，无法把该视频转换为 MP4。");
            string target=dest.Stage();
            try{
                string common="-nostdin -hide_banner -loglevel error -xerror -n -protocol_whitelist file -format_whitelist mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,avi,flv,asf,mpeg,mpegvideo -i "+Quote(path)+" -map 0:V:0 -map 0:a? -sn -dn -map_metadata -1 ";
                string end=" -movflags +faststart -f mp4 "+Quote(target);
                bool ok=Execute(exe,common+"-c copy"+end,ct);
                if(!ok){
                    Folder.Discard(target);
                    ok=Execute(exe,common+"-c:v libx264 -pix_fmt yuv420p -preset fast -crf 19 -c:a aac -b:a 160k"+end,ct);
                }
                if(!ok)throw new IOException("FFmpeg 未能转换此视频，请检查文件格式和剩余空间。");
                CheckMp4(target,ct);
                ct.ThrowIfCancellationRequested();
                return target;
            }catch{Folder.Discard(target);throw;}
        }
    }
}

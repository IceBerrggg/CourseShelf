using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Collections.Generic;

namespace CourseShelf {
    sealed class PlaybackPiece {
        public int frames, lead, retries;
        public double start,stop;
        public string raw,mp4,pcm;
        public int audioOffset;
        public double progress,played;
    }
    static partial class Video {
        static readonly CultureInfo Invariant=CultureInfo.InvariantCulture;
        const string Cpu="-c:v libx264 -preset veryfast -crf 17 -threads 4";
        const string Gpu="-c:v h264_nvenc -preset p4 -tune hq -rc vbr -cq 18 -b:v 0";
        static string encoder;
        public static string QualityEncoder(CancellationToken ct){
            if(encoder==null){
                CheckTools();
                string test="-nostdin -hide_banner -loglevel error -f lavfi -i color=size=1280x720:rate=30 -frames:v 8 "+Gpu+" -f null -";
                encoder=Execute(Find("ffmpeg"),test,ct)?Gpu:Cpu;
            }
            return encoder==Gpu?"NVENC":"x264";
        }
        static Dictionary<string,string> StreamData(string file,string which,CancellationToken ct){
            var result=new Dictionary<string,string>();
            var args="-v error -protocol_whitelist file -f mov -select_streams "+which+
                " -show_entries stream=codec_name,width,height,avg_frame_rate,r_frame_rate,nb_frames,duration,sample_rate,channels -of default=nw=1 "+Quote(file);
            ct.ThrowIfCancellationRequested();
            using(var p=Process.Start(new ProcessStartInfo(Find("ffprobe"),args){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true})){
                string output=p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if(p.ExitCode!=0)throw new IOException("无法读取 MP4 轨道。");
                foreach(string row in output.Split('\n')){
                    int i=row.IndexOf('=');
                    if(i>0)result[row.Substring(0,i)]=row.Substring(i+1).Trim();
                }
            }
            ct.ThrowIfCancellationRequested();
            return result;
        }
        public static bool Is30(string path,int frames,CancellationToken ct){
            var v=StreamData(path,"V:0",ct);
            int n;
            return v.ContainsKey("avg_frame_rate")&&v["avg_frame_rate"]=="30/1"&&v["r_frame_rate"]=="30/1"
                &&(frames==0||int.TryParse(v["nb_frames"],out n)&&n==frames);
        }
        // Keep an existing 30 fps original intact. Only the video needs conversion otherwise.
        public static string File30(Folder folder,string input,CancellationToken ct){
            CheckTools();
            if(Is30(input,0,ct))return input;
            QualityEncoder(ct);
            string output=folder.Stage();
            try{
                string begin="-nostdin -v error -n -xerror -protocol_whitelist file -f mov -i "+Quote(input)
                    +" -map 0:V:0 -map 0:a? -vf fps=30,format=yuv420p -c:a copy ";
                string end=" -movflags +faststart -f mp4 "+Quote(output);
                if(!Execute(Find("ffmpeg"),begin+encoder+end,ct)){
                    Folder.Discard(output);
                    if(encoder==Cpu||!Execute(Find("ffmpeg"),begin+Cpu+end,ct))throw new IOException("30 帧视频转换失败。");
                }
                if(!Is30(output,0,ct))throw new IOException("文件未通过 30 帧校验。");
                return output;
            }catch{Folder.Discard(output);throw;}
        }
        public static void EncodePiece(PlaybackPiece part,int width,int height,CancellationToken ct){
            string filter="fps=30:start_time=0,tpad=stop_mode=clone:stop_duration=0.18,trim=start_frame="+part.lead+
                ":end_frame="+(part.lead+part.frames)+",setpts=PTS-STARTPTS,scale="+width+":"+height+",format=yuv420p";
            string prefix="-nostdin -v error -n -xerror -threads 2 -protocol_whitelist file -f matroska -i "+Quote(part.raw)+
                " -map 0:V:0 -filter_threads 2 -vf "+filter+" ";
            string suffix=" -bf 0 -g 60 -video_track_timescale 90000 -f mp4 "+Quote(part.mp4)+
                " -map 0:a:0 -c:a pcm_s16le -ar 48000 -ac 2 -f s16le "+Quote(part.pcm);
            string selected=encoder;
            if(!Execute(Find("ffmpeg"),prefix+selected+suffix,ct)){
                Folder.Discard(part.mp4);Folder.Discard(part.pcm);
                if(selected==Cpu||!Execute(Find("ffmpeg"),prefix+Cpu+suffix,ct))throw new IOException("分段编码失败，请检查可用空间。");
                encoder=Cpu;
            }
            if(!Is30(part.mp4,part.frames,ct))throw new IOException("分段帧数不符。");
            double audio=new FileInfo(part.pcm).Length/192000.0;
            if(audio<(part.frames+part.lead)/30.0-.15||audio>part.stop-part.start+1.0||Math.Abs(audio-part.played)>.28)
                throw new IOException("分段音频时长不符。");
        }

        // 48 kHz, signed 16-bit stereo. Align overlaps by matching 2 ms energy envelopes.
        const int Rate=48000,Step=96,Fade=1440;
        static double[] Envelope(string file,int center,int span){
            byte[] block=new byte[Rate*span*4];
            using(var stream=File.OpenRead(file)){
                stream.Position=(center-Rate*span/2)*4L;
                int got=0;
                while(got<block.Length){
                    int n=stream.Read(block,got,block.Length-got);
                    if(n==0)break;
                    got+=n;
                }
            }
            var env=new double[block.Length/4/Step];
            for(int i=0;i<env.Length;i++){
                double energy=0;
                for(int j=0;j<Step;j++){
                    int at=(i*Step+j)*4;
                    double l=BitConverter.ToInt16(block,at),r=BitConverter.ToInt16(block,at+2);
                    energy+=l*l+r*r;
                }
                env[i]=Math.Log(1+energy/Step);
            }
            return env;
        }
        static int Align(PlaybackPiece left,PlaybackPiece right){
            var a=Envelope(left.pcm,(left.lead+left.frames)*1600+left.audioOffset,3);
            var b=Envelope(right.pcm,right.lead*1600,5);
            double best=0.58;int shift=0;
            for(int d=-500;d<=500;d++){
                double sx=0,sy=0,xx=0,yy=0,xy=0;
                for(int i=250;i<1250;i++){
                    double x=a[i],y=b[i+500+d];
                    sx+=x;sy+=y;xx+=x*x;yy+=y*y;xy+=x*y;
                }
                double score=(xy-sx*sy/1000)/Math.Sqrt(Math.Max(1,xx-sx*sx/1000)*Math.Max(1,yy-sy*sy/1000));
                if(score>best+1e-6||(Math.Abs(score-best)<1e-6&&Math.Abs(d*Step)<Math.Abs(shift))){best=score;shift=d*Step;}
            }
            return shift;
        }
        static void CopySamples(FileStream file,Stream output,int samples,CancellationToken ct){
            byte[] buffer=new byte[262144];
            int left=samples*4;
            while(left>0){
                ct.ThrowIfCancellationRequested();
                int got=file.Read(buffer,0,Math.Min(buffer.Length,left));
                if(got==0){
                    if(left>Rate*4*.20)throw new IOException("音频提前中止。");
                    output.Write(new byte[left],0,left);break;
                }
                output.Write(buffer,0,got);left-=got;
            }
        }
        static void JoinAudio(PlaybackPiece[] parts,string audio,CancellationToken ct){
            using(var output=new FileStream(audio,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                byte[] tail=null;
                for(int i=0;i<parts.Length;i++){
                    var part=parts[i];
                    if(i>0)part.audioOffset=Align(parts[i-1],part);
#if TEST
                    File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"alignment.log"),"Part "+i+" shift "+(part.audioOffset/48000.0).ToString("F3")+" s"+Environment.NewLine);
#endif
                    int length=part.frames*1600;
                    if(i==parts.Length-1)part.audioOffset=Math.Min(part.audioOffset,
                        Math.Max(0,(int)(new FileInfo(part.pcm).Length/4)-part.lead*1600-length));
                    using(var input=File.OpenRead(part.pcm)){
                        input.Position=(part.lead*1600+part.audioOffset)*4L;
                        if(tail!=null){
                            byte[] head=new byte[Fade*4];
                            if(input.Read(head,0,head.Length)!=head.Length)throw new IOException("音频交界处不完整。");
                            for(int n=0;n<head.Length;n+=2){
                                double mix=(n/4)/(double)(Fade-1);
                                short sample=(short)Math.Round(BitConverter.ToInt16(tail,n)*(1-mix)+BitConverter.ToInt16(head,n)*mix);
                                head[n]=(byte)sample;head[n+1]=(byte)(sample>>8);
                            }
                            output.Write(head,0,head.Length);length-=Fade;
                        }
                        CopySamples(input,output,length,ct);
                        if(i+1<parts.Length){
                            tail=new byte[Fade*4];
                            if(input.Read(tail,0,tail.Length)!=tail.Length)throw new IOException("音频缺少衔接区间。");
                        }
                    }
                }
            }
        }
        public static void FinishQuality(string work,PlaybackPiece[] parts,string output,CancellationToken ct){
            string list=Path.Combine(work,"clips.txt"),audio=Path.Combine(work,"joined.pcm");
            File.WriteAllLines(list,parts.Select(p=>"file "+Path.GetFileName(p.mp4)),System.Text.Encoding.ASCII);
            JoinAudio(parts,audio,ct);
            string args="-nostdin -loglevel error -n -xerror -protocol_whitelist file -f concat -safe 1 -i "+Quote(list)+
                " -f s16le -ar 48000 -ac 2 -i "+Quote(audio)+
                " -map 0:v:0 -map 1:a:0 -c:v copy -c:a aac -b:a 256k -movflags +faststart -f mp4 "+Quote(output);
            if(!Execute(Find("ffmpeg"),args,ct))throw new IOException("30 帧 MP4 合并失败。");
            int frames=parts.Sum(p=>p.frames);
            VerifyTracks(output,frames/30.0,ct);
            var a=StreamData(output,"a:0",ct);
            if(!Is30(output,frames,ct)||a["sample_rate"]!="48000"||a["channels"]!="2"||Math.Abs(double.Parse(a["duration"],Invariant)-frames/30.0)>.075)
                throw new IOException("帧率、帧数或声音同步校验未通过。");
        }
    }
}

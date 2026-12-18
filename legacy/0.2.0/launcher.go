package main
import (
 "crypto/sha256"
 _ "embed"
 "encoding/hex"
 "fmt"
 "os"
 "os/exec"
 "path/filepath"
 "strings"
 "syscall"
 "unsafe"
)
//go:embed Main.cs
var source []byte
var user32=syscall.NewLazyDLL("user32.dll")
var msg=user32.NewProc("MessageBoxW")
func message(s string){a,_:=syscall.UTF16PtrFromString(s); b,_:=syscall.UTF16PtrFromString("CleanUninstaller 0.2.0");msg.Call(0,uintptr(unsafe.Pointer(a)),uintptr(unsafe.Pointer(b)),0x10)}
func hash(b []byte)string{a:=sha256.Sum256(b);return hex.EncodeToString(a[:])}
func run()error{
 me,e:=os.Executable();if e!=nil{return e};dir:=filepath.Dir(me); app:=filepath.Join(dir,"CleanUninstaller.App.exe"); mark:=filepath.Join(dir,".build-v2.txt")
 sig,_:=os.ReadFile(mark);bin,_:=os.ReadFile(app)
 expected:=hash(source)+"\n"+hash(bin)
 if len(bin)==0||strings.TrimSpace(string(sig))!=expected{
  win:=os.Getenv("WINDIR");if win==""{win=`C:\Windows`};compiler:=filepath.Join(win,"Microsoft.NET","Framework64","v4.0.30319","csc.exe");if _,e=os.Stat(compiler);e!=nil{return fmt.Errorf("Windows 기본 .NET Framework C# 컴파일러가 없습니다.\n%s",compiler)}
  temp,e:=os.MkdirTemp(dir,".cu-build-");if e!=nil{return fmt.Errorf("압축을 쓰기 가능한 폴더에 풀어 주세요: %w",e)};defer os.RemoveAll(temp)
  src:=filepath.Join(temp,"Main.cs");out:=filepath.Join(temp,"CleanUninstaller.App.exe");if e=os.WriteFile(src,append([]byte{0xef,0xbb,0xbf},source...),0600);e!=nil{return e}
  cmd:=exec.Command(compiler,"/nologo","/target:winexe","/platform:x64","/optimize+","/utf8output","/codepage:65001","/langversion:5","/reference:System.dll","/reference:System.Core.dll","/reference:System.Windows.Forms.dll","/reference:System.Drawing.dll","/reference:System.Web.Extensions.dll","/out:"+out,src);cmd.Dir=temp;cmd.SysProcAttr=&syscall.SysProcAttr{HideWindow:true,CreationFlags:0x08000000}
  output,err:=cmd.CombinedOutput();_ = os.WriteFile(filepath.Join(dir,"build.log"),output,0600);if err!=nil{return fmt.Errorf("C# 컴파일 실패. 같은 폴더의 build.log를 보내 주세요.\n%s",string(output))}
  bin,e=os.ReadFile(out);if e!=nil{return e};if len(bin)<2||string(bin[:2])!="MZ"{return fmt.Errorf("실행 파일 검증 실패")};if e=os.Remove(app);e!=nil&&!os.IsNotExist(e){return e};if e=os.Rename(out,app);e!=nil{return e};if e=os.WriteFile(mark,[]byte(hash(source)+"\n"+hash(bin)),0600);e!=nil{return e}
 }
 c:=exec.Command(app);c.Dir=dir;if e=c.Start();e!=nil{return e};return c.Process.Release()
}
func main(){if e:=run();e!=nil{message(e.Error())}}

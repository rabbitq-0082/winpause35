using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
class T:ITypeLibImporterNotifySink{
 [DllImport("oleaut32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
 static extern void LoadTypeLibEx(string file,int reg, out System.Runtime.InteropServices.ComTypes.ITypeLib type);
 public void ReportEvent(ImporterEventKind k,int code,string strInfo){}
 public Assembly ResolveRef(object t){return null;}
 public static void Main(){
   System.Runtime.InteropServices.ComTypes.ITypeLib tl;
   LoadTypeLibEx(Environment.SystemDirectory+@"\UIAutomationCore.dll",2,out tl);
   var b=new TypeLibConverter().ConvertTypeLibToAssembly(tl,"WUInterop.dll",TypeLibImporterFlags.SafeArrayAsSystemArray,new T(),null,null,"NativeUIA",null);
   b.Save("WUInterop.dll");
   foreach (var t in b.GetTypes())if(t.Name=="IUIAutomationElement"||t.Name=="IUIAutomation"||t.Name=="IUIAutomationElementArray"||t.Name=="IUIAutomationSelectionItemPattern"||t.Name=="IUIAutomationInvokePattern"||t.Name=="IUIAutomationValuePattern"){
      Console.WriteLine(t.FullName);
      foreach (var m in t.GetMethods()) if(!m.Name.Contains("Cached") && !m.Name.Contains("BuildCache") && (m.Name.Contains("Current")||m.Name.StartsWith("Find")||m.Name.Contains("Condition")||m.Name.Contains("Element")||m.Name.Contains("Length")||m.Name.Contains("Invoke")||m.Name.Contains("Selection")))Console.WriteLine(m);
   }
 }
}

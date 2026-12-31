using Mono.Cecil; using Mono.Cecil.Cil; using System.Text.RegularExpressions;
if(args.Length<2||(args[0]!="scan"&&args.Length<3)){ Console.WriteLine("Reads .NET DLLs, changes nothing.\n  scan il <dll> <pattern>       the code (IL) of the methods whose Type::Method fits the pattern\n  scan methods <dll> <pattern>  their names and sizes\n  scan callers <dll> <pattern>  what uses a member that fits the pattern\n  scan scan <dll> [<dll>...]    Unity messages, physics calls, type searches and other expensive calls in whole DLLs"); return; }
var rp=new ReaderParameters{ReadingMode=ReadingMode.Deferred,InMemory=true};
IEnumerable<TypeDefinition> All(ModuleDefinition m)=>m.GetTypes();
if(args[0]=="il"){ var m=ModuleDefinition.ReadModule(args[1],rp); var rx=new Regex(args[2]);
 foreach(var t in All(m)) foreach(var me in t.Methods) if(rx.IsMatch(t.FullName+"::"+me.Name)&&me.HasBody){Console.WriteLine("== "+me.FullName); foreach(var i in me.Body.Instructions) Console.WriteLine("  "+i.OpCode+" "+(i.Operand is Instruction x?("-> "+x.Offset.ToString("x")):i.Operand)+"   ;"+i.Offset.ToString("x"));} return;}
if(args[0]=="methods"){ var m=ModuleDefinition.ReadModule(args[1],rp); var rx=new Regex(args[2]);
 foreach(var t in All(m)) foreach(var me in t.Methods) if(rx.IsMatch(t.FullName+"::"+me.Name)) Console.WriteLine(me.FullName+" size="+(me.HasBody?me.Body.CodeSize:0)); return;}
if(args[0]=="callers"){ var m=ModuleDefinition.ReadModule(args[1],rp); var rx=new Regex(args[2]);
 foreach(var t in All(m)) foreach(var me in t.Methods) if(me.HasBody) foreach(var i in me.Body.Instructions) if(i.Operand is MemberReference r&&rx.IsMatch(r.FullName)) {Console.WriteLine(t.FullName+"::"+me.Name+"  "+i.OpCode+" "+r.FullName);} return;}
// scan
var hot=new Regex(@"UnityEngine\.(Physics::(?!get_)|MeshCollider::set_sharedMesh|Physics::BakeMesh|Time::set_|GameObject::AddComponent|Object::Find|Resources::FindObjects|Collider::|Rigidbody::)|AccessTools::(TypeByName|AllTypes)|System\.GC::Collect|Thread::Sleep|AppDomain::GetAssemblies|PlayerLoop::SetPlayerLoop");
var msgs=new HashSet<string>{"FixedUpdate","OnCollisionEnter","OnCollisionStay","OnCollisionExit","OnTriggerEnter","OnTriggerStay","OnTriggerExit","Update","LateUpdate","OnGUI"};
var res=new string[args.Length];
Parallel.For(1,args.Length,k=>{ var sb=new System.Text.StringBuilder(); try{ var m=ModuleDefinition.ReadModule(args[k],rp); sb.AppendLine("##### "+Path.GetFileName(args[k]));
 int n=0; foreach(var t in All(m)){ foreach(var me in t.Methods){ n++; if(msgs.Contains(me.Name)&&me.Parameters.Count<=1&&!me.IsStatic) sb.AppendLine("  MSG "+t.FullName+"."+me.Name+" il="+(me.HasBody?me.Body.CodeSize:0));
  foreach(var a in me.CustomAttributes.Concat(t.CustomAttributes)) if(a.AttributeType.Name=="HarmonyPatch"){ var s=string.Join(",",a.ConstructorArguments.Select(c=>c.Value?.ToString())); if(s.Contains("Fixed")||s.Contains("Collision")||s.Contains("Trigger")) sb.AppendLine("  HP "+t.FullName+"."+me.Name+" <- "+s);}
  if(!me.HasBody) continue; var c2=new Dictionary<string,int>(); foreach(var i in me.Body.Instructions){ if(i.Operand is MethodReference r&&hot.IsMatch(r.DeclaringType.FullName+"::"+r.Name)){ var key=r.DeclaringType.Name+"."+r.Name+(r is GenericInstanceMethod g?"<"+string.Join(",",g.GenericArguments.Select(x=>x.Name))+">":""); c2[key]=c2.GetValueOrDefault(key)+1;} else if(i.Operand is string str&&str.Contains("FixedUpdate")) c2["\""+(str.Length>50?str[..50]:str)+"\""]=1; }
  if(c2.Count>0) sb.AppendLine("  "+t.FullName+"."+me.Name+": "+string.Join(", ",c2.Select(p=>p.Key+(p.Value>1?"x"+p.Value:""))));}} sb.AppendLine("  ("+n+" methods)");}catch(Exception e){sb.AppendLine("ERR "+args[k]+" "+e.Message);} res[k]=sb.ToString();});
foreach(var s in res) Console.Write(s);

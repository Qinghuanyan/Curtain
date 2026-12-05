const APPS=[
{n:"notepad",exe:"notepad.exe",pid:"8812",win:1,title:"无标题 - 记事本",hide:true,tb:false,cap:false},
{n:"msedge",exe:"msedge.exe",pid:"3311",win:5,title:"BUUCTF reverse解题汇总",hide:false,tb:false,cap:true},
{n:"explorer",exe:"explorer.exe",pid:"4120",win:3,title:"Program Manager",hide:false,tb:false,cap:false},
{n:"WeChat",exe:"WeChat.exe",pid:"3 pid",win:3,title:"微信",hide:false,tb:false,cap:false},
{n:"Code",exe:"Code.exe",pid:"1290",win:2,title:"index.html - Curtain",hide:false,tb:false,cap:false},
{n:"Taskmgr",exe:"Taskmgr.exe",pid:"3188",win:1,title:"任务管理器",hide:false,tb:false,cap:false}];
function sw(on){return '<span class="sw" role="switch" aria-checked="'+on+'" tabindex="0"></span>'}
document.addEventListener("click",function(e){
 var t=e.target.closest(".sw");if(t){t.setAttribute("aria-checked",t.getAttribute("aria-checked")==="true"?"false":"true");return}
 var b=e.target.closest("[data-page]");if(b){
  document.querySelectorAll("[data-page]").forEach(function(x){x.setAttribute("aria-current",x.dataset.page===b.dataset.page?"page":"false")});
  document.querySelectorAll("[data-view]").forEach(function(v){v.hidden=v.dataset.view!==b.dataset.page})}});
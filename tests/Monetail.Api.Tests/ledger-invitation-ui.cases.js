"use strict";
const test=require('node:test'), assert=require('node:assert/strict'), vm=require('node:vm'), fs=require('node:fs'), path=require('node:path');
const pages=path.resolve(__dirname,'../../src/Monetail.Api/Pages');
const authPages=path.resolve(__dirname,'../../src/Monetail.Authentication/Pages');
const passkeyClient=fs.readFileSync(path.join(authPages,'PasskeyClient.js'),'utf8');
const account='11111111-1111-4111-8111-111111111111', ledger='22222222-2222-4222-8222-222222222222', token='S'.repeat(43);
const flush=()=>new Promise(setImmediate);
const base='https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#';
const problem=(code,status=409)=>({type:base+code,title:'問題',status,detail:'安全な説明'});
const legacyInvalid={code:'invitation_invalid',message:'無効',field:null,latest:null,permissions:null};
const ledgerResponse={ledgerId:ledger,name:'家計簿',role:'Viewer',revision:account,myPersonId:null};
const storageKey='monetail.ledgerInvitation';
const confirmed404=()=>new Response(JSON.stringify(problem('not_found',404)),{status:404,headers:{'Content-Type':'application/problem+json'}});
const confirmed409=code=>new Response(JSON.stringify(problem(code)),{status:409,headers:{'Content-Type':'application/problem+json'}});
const invalid404=()=>raw(JSON.stringify(problem('invitation_invalid',404)),404);
const raw=(body,status=409,media='application/problem+json')=>new Response(body,{status,headers:media?{'Content-Type':media}:{}});
const saved=p=>JSON.parse(p.storage.get(storageKey));
function expectLogin(p) {
 assert.equal(p.moves.length,1);
 const url=new URL(p.moves[0],'https://monetail.example.test');
 assert.equal(url.origin,'https://monetail.example.test');
 assert.equal(url.pathname,'/auth/login');
 assert.deepEqual([...url.searchParams],[['returnUrl','/ledger-invitation']]);
 assert.equal(url.hash,'');
}
async function page({storage=new Map(),hash='#token='+token,pending=false,preview='valid',fail=false,logged=true,broken=false,previewFail=false,previewCode=null,invalidPreviewBody=false,acceptStatus=200,previewReply,acceptReply,checkReplies=[],switchOnCall,failTokenRemoval=false,failRemove=false,failWrite=false,failClearWrite=false,intercept,signals=AbortSignal}={}) {
 const elements=new Map(),calls=[],moves=[];let who=account,checkStatus=200,expiry='2030-01-01T00:00:00Z';
 if(pending)storage.set('monetail.ledgerInvitation',JSON.stringify({token,pending:{accountId:account,ledgerId:ledger}}));
 const el=id=>{if(!elements.has(id))elements.set(id,{hidden:false,textContent:'',disabled:false,handlers:{},addEventListener(n,f){this.handlers[n]=f;}});return elements.get(id);};
 const location={hash,search:'',origin:'https://monetail.example.test',assign(v){moves.push(v);}};
 const window={addEventListener(name,listener){this[name]=listener;}};
 for(const id of ['preview','accept','check','back'])el(id);Object.defineProperty(window,'localStorage',{get(){throw Error('forbidden');}});
 const sessionStorage={
  getItem(k){assert.equal(location.hash,'');if(broken)throw Error();return storage.get(k)||null;},
  setItem(k,v){assert.equal(location.hash,'');if(broken||failWrite||failClearWrite&&v==='null'||failTokenRemoval&&JSON.parse(v)?.pending&&!JSON.parse(v).token){if(failTokenRemoval==='once')failTokenRemoval=false;throw Error();}storage.set(k,v);},
  removeItem(k){if(broken||failRemove)throw Error();storage.delete(k);}
 };
 const reply=(status,data)=>raw(JSON.stringify(data),status,'application/json');
 const ctx=vm.createContext({window,document:{getElementById:el,querySelectorAll:()=>['preview','accept','check','back'].map(el)},location,history:{replaceState(a,b,url){assert.equal(url,'/ledger-invitation');location.hash='';}},sessionStorage,AbortController,AbortSignal:signals,Response,URL,URLSearchParams,Uint8Array,TextDecoder,atob,btoa,
 async fetch(url,options={}){assert.equal(location.hash,'');assert.ok(!url.includes(token));calls.push({url,options});if(switchOnCall?.(url,calls))who=ledger;
 if(intercept){const result=await intercept(url,options,calls,storage);if(result!==undefined)return result;}
 if(url==='/auth/me')return reply(logged?200:401,{authUserId:who,displayName:'本人',isGlobalAdmin:false,expiresAtUtc:expiry,verifiedAtUtc:'2026-01-01T00:00:00Z'});
 if(url==='/auth/csrf')return reply(200,{token:'csrf',authUserId:who});
 if(url.endsWith('/preview') && previewFail)throw Error('offline');
 if(url.endsWith('/preview') && invalidPreviewBody)return raw(null,preview,null);
 if(url.endsWith('/preview') && previewReply)return previewReply();
 if(url.endsWith('/preview') && previewCode)return previewCode==='invitation_invalid'?invalid404():confirmed409(previewCode);
 if(url.endsWith('/preview'))return reply(typeof preview==='number'?preview:200,{status:preview,ledgerId:ledger,ledgerName:'<家計簿>',expiresAtUtc:'2030-01-01T00:00:00Z'});
 if(url.endsWith('/accept')){if(fail)throw Error('lost');if(acceptReply)return acceptReply();return reply(acceptStatus,{status:'joined',ledger:ledgerResponse});}
 if(checkReplies.length)return checkReplies.shift()();
 return checkStatus===404?confirmed404():reply(checkStatus,ledgerResponse);}});
 vm.runInContext(passkeyClient,ctx);
 vm.runInContext(fs.readFileSync(path.join(pages,"BusinessHttp.js"),"utf8"),ctx);
 vm.runInContext(fs.readFileSync(path.join(pages,'LedgerInvitation.js'),'utf8'),ctx);
 await flush();return {el,calls,moves,storage,
 async event(type,properties={}){await window[type](properties);await flush();},
 async link(value){location.hash=value;await window.hashchange({});await flush();},
 click:async id=>{await el(id).handlers.click();await flush();},account(v){who=v;},expiry(v){expiry=v;},check(v){checkStatus=v;}};
}
test('参加は明示操作だけ、完了は同じ画面に継続表示しトークンを消す',async()=>{const p=await page();assert.match(p.el('message').textContent,/<家計簿>/);assert.match(p.el('account-name').textContent,/本人/);assert.equal(p.calls.filter(c=>c.url.endsWith('/accept')).length,0);await p.click('accept');assert.match(p.el('message').textContent,/Windows版/);assert.equal(p.storage.size,0);assert.equal(p.moves.length,0);});
test('参加済みはトークンを削除',async()=>{const p=await page({preview:'already_member'});assert.equal(p.storage.size,0);assert.equal(p.el('accept').hidden,true);});
for(const status of [400,404,409])test('状態だけでは利用不可と確定しない:'+status,async()=>{const p=await page({preview:status});assert.equal(saved(p).token,token);assert.equal(p.el('preview').hidden,false);assert.equal(p.el('accept').hidden,true);});
test('未ログインは秘密を持つタブでログインへ誘導し記録を保持',async()=>{const p=await page({logged:false});expectLogin(p);assert.equal(p.storage.size,1);assert.equal(p.calls.length,1);});
for(const form of ['N','D'])test('旧記録からの参加確認はUUIDを小文字Dで送り、結果不明・本人の照合を維持:'+form,async()=>{
 const id='abcdef21-dcba-4abc-8fed-0123456789ab';
 const storedId=(form==='N'?id.replaceAll('-',''):id).toUpperCase();
 const original={token,pending:{accountId:account.replaceAll('-',''),ledgerId:storedId}};
 const restore=()=>new Map([[storageKey,JSON.stringify(original)]]);
 const p=await page({storage:restore(),hash:'',checkReplies:[
  ()=>raw(JSON.stringify({...ledgerResponse,ledgerId:ledger}),200,'application/json'),
  ()=>raw(JSON.stringify({...ledgerResponse,ledgerId:id.toUpperCase()}),200,'application/json')
 ]});
 assert.deepEqual(p.calls.map(c=>c.url),['/auth/me']);
 await p.click('check');
 assert.deepEqual(p.calls.map(c=>c.url),['/auth/me','/auth/me','/ledgers/'+id]);
 assert.deepEqual(saved(p),original);
 await p.click('check');
 assert.deepEqual(p.calls.map(c=>c.url),['/auth/me','/auth/me','/ledgers/'+id,'/auth/me','/ledgers/'+id]);
 assert.equal(p.storage.size,0);
 assert.match(p.el('message').textContent,/Windows版/);
 const other=await page({storage:restore(),hash:''});
 other.account(ledger);
 await other.click('check');
 assert.deepEqual(other.calls.map(c=>c.url),['/auth/me','/auth/me']);
 assert.equal(other.storage.size,0);
 assert.match(other.el('message').textContent,/異なるアカウント/);
});
test('応答喪失を再読込しても自動preview・acceptせず本人GETで完了確認',async()=>{const p=await page({fail:true});await p.click('accept');const q=await page({storage:p.storage,hash:''});assert.deepEqual(q.calls.map(c=>c.url),['/auth/me']);await q.click('check');assert.deepEqual(q.calls.map(c=>c.url),['/auth/me','/auth/me','/ledgers/'+ledger]);assert.match(q.el('message').textContent,/Windows版/);assert.equal(q.storage.size,0);});
test('正常404は同じトークンでacceptを一度再送し、応答喪失は記録を維持',async()=>{
 const p=await page({pending:true,hash:'',fail:true});p.check(404);await p.click('check');
 assert.deepEqual(p.calls.map(c=>c.url),['/auth/me','/auth/me','/ledgers/'+ledger,'/auth/me','/auth/csrf','/ledger-invitations/accept']);
 assert.deepEqual(JSON.parse(p.calls.at(-1).options.body),{token});
 assert.equal(p.el('accept').hidden,true);assert.equal(p.el('check').hidden,false);assert.equal(saved(p).token,token);
});
for(const status of [401,503])test('確認失敗は結果不明のまま:'+status,async()=>{const p=await page({pending:true,hash:''});p.check(status);await p.click('check');assert.equal(p.storage.size,1);assert.equal(p.calls.length,3);});
test('別アカウントは元のGET・acceptを送らない',async()=>{const p=await page({pending:true,hash:''});p.account(ledger);await p.click('check');await p.click('accept');assert.ok(p.calls.every(c=>c.url==='/auth/me'));assert.equal(p.storage.size,0);});
test('preview後の別アカウントにも参加操作を引き継がない',async()=>{const p=await page();p.account(ledger);await p.click('accept');assert.equal(p.calls.filter(c=>c.url.endsWith('/accept')).length,0);});
test('保存不能ならAPIを呼ばずURLから秘密を除去',async()=>{const p=await page({broken:true});assert.equal(p.calls.length,0);assert.equal(p.el('accept').hidden,true);});
test('戻るは一時情報を消す',async()=>{const p=await page();await p.click('back');assert.equal(p.storage.size,0);assert.deepEqual(p.moves,['/auth/login?settings']);});
for(const target of ['/ledger-invitation','/ledger-invitation?token=secret','https://wrong.example/ledger-invitation','/ledger-invitation#token','https://username@monetail.example.test/ledger-invitation'])test('固定の招待戻り先だけを追加:'+target,async()=>{let assigned;const ctx=vm.createContext({window:{},location:{origin:'https://monetail.example.test',search:'?returnUrl='+encodeURIComponent(target),assign(v){assigned=v;}},URL,URLSearchParams,Uint8Array,atob,btoa});vm.runInContext(passkeyClient.replace('/* additional-return-path */ null',JSON.stringify('/ledger-invitation')),ctx);assert.equal(ctx.window.AuthPasskeys.continueAuthorization(),target==='/ledger-invitation');if(assigned)assert.equal(assigned,'https://monetail.example.test/ledger-invitation');});

test('通常の戻るは本人確認済みを示し、一時情報を削除',async()=>{
 const p=await page();assert.equal(p.el('back').hidden,false);
 assert.equal(p.el('back').textContent,'アカウント設定に戻る');
 await p.click('back');assert.equal(p.storage.size,0);assert.deepEqual(p.moves,['/auth/login?settings']);
});
for(const code of ['invitation_invalid','invitation_expired','invitation_used','invitation_revoked'])test('利用不可では戻るを含め操作を出さない:'+code,async()=>{
 const p=await page({preview:409,previewCode:code});
 assert.equal(p.el('message').textContent,code==='invitation_expired'?'招待の期限が切れています。':code==='invitation_used'?'この招待リンクは使用済みです。':'無効な招待です。');
 for(const id of ['back','preview','accept','check'])assert.equal(p.el(id).hidden,true,id);
 await p.click('back');assert.equal(p.moves.length,0);assert.equal(p.storage.size,0);
});
test('通常の通信失敗では確認再試行と通常の戻るを維持',async()=>{
 const p=await page({previewFail:true});assert.equal(p.el('preview').hidden,false);assert.equal(p.el('back').hidden,false);assert.equal(p.storage.size,1);
});
test('別アカウントは記録を破棄して操作終了、401なら元の本人だけが明示確認を再開',async()=>{
 const p=await page({pending:true,hash:''});p.account(ledger);
 await p.click('check');
 assert.equal(p.el('back').hidden,false);assert.equal(p.el('back').textContent,'アカウント設定に戻る');
 await p.click('accept');assert.equal(p.storage.size,0);assert.ok(p.calls.every(c=>c.url==='/auth/me'));
 const loggedOut=await page({pending:true,hash:'',logged:false});const saved=loggedOut.storage.get(storageKey);
 assert.deepEqual(loggedOut.calls.map(c=>c.url),['/auth/me']);
 expectLogin(loggedOut);assert.equal(loggedOut.storage.get(storageKey),saved);
 const restored=await page({storage:loggedOut.storage,hash:''});assert.deepEqual(restored.calls.map(c=>c.url),['/auth/me']);await restored.click('check');
 assert.deepEqual(restored.calls.map(c=>c.url),['/auth/me','/auth/me','/ledgers/'+ledger]);assert.equal(restored.storage.size,0);assert.match(restored.el('message').textContent,/Windows版/);
});

test('招待の確認・参加とも直前にCSRFトークンを取得する',async()=>{
 const p=await page();await p.click('accept');
 assert.deepEqual(p.calls.map(c=>c.url),['/auth/me','/auth/csrf','/ledger-invitations/preview','/auth/me','/auth/csrf','/ledger-invitations/accept']);
 for(const i of [2,5]){
  const request=p.calls[i].options;
  assert.equal(request.method,'POST');assert.equal(request.credentials,'same-origin');assert.equal(request.cache,'no-store');
  assert.equal(request.headers['X-CSRF-TOKEN'],'csrf');assert.equal(request.headers['Content-Type'],'application/json');
  assert.deepEqual(JSON.parse(request.body),{token});
 }
});
test('本文のない招待拒否を利用不能と確定せず保持',async()=>{
 const p=await page({preview:400,invalidPreviewBody:true});
 assert.equal(p.el('preview').hidden,false);assert.equal(saved(p).token,token);
});
test('確認時に認証が失効したらログインを案内し招待を保持',async()=>{
 const p=await page({preview:401});
 expectLogin(p);assert.equal(p.storage.size,1);
});
for(const acceptStatus of [400,409,503])test('参加エラーは結果不明の記録を保持:'+acceptStatus,async()=>{
 const p=await page({acceptStatus});await p.click('accept');
 assert.equal(p.el('message').textContent,'参加できたか確認できませんでした。');
 assert.ok(JSON.parse(p.storage.get('monetail.ledgerInvitation')).pending);
});


test('確認の503では招待を保持し、明示操作までプレビューも参加も再送しない',async()=>{
 const p=await page({preview:503});
 assert.equal(JSON.parse(p.storage.get('monetail.ledgerInvitation')).token,token);
 assert.equal(p.el('preview').hidden,false);
 assert.equal(p.el('accept').hidden,true);
 assert.equal(p.calls.filter(c=>c.url.endsWith('/preview')).length,1);
 assert.equal(p.calls.filter(c=>c.url.endsWith('/accept')).length,0);
});

test('参加直前の本人情報が不正なら旧本人のまま参加しない',async()=>{
 const p=await page();p.expiry(null);await p.click('accept');
 assert.equal(p.calls.some(c=>c.url.endsWith('/accept')),false);
 assert.equal(p.storage.size,1);
});

const unavailableCodes=['invitation_used','invitation_revoked','invitation_expired','invitation_invalid'];
for(const code of unavailableCodes){
 const response=()=>code==='invitation_invalid'?invalid404():confirmed409(code);
 test('初回acceptの利用不能確定で記録を全削除:'+code,async()=>{
  const p=await page({acceptReply:response});await p.click('accept');
  assert.equal(p.storage.size,0);
  assert.equal(p.el('back').hidden,true);assert.equal(p.el('check').hidden,true);
  assert.equal(p.calls.filter(c=>c.url.startsWith('/ledgers/')).length,0);
 });
 for(const status of [200,404,503,401])test('復旧acceptの利用不能確定後はトークンだけ削除して本人・個別GET:'+code+'/'+status,async()=>{
  const p=await page({pending:true,hash:'',acceptReply:response,checkReplies:[confirmed404,()=>status===404?confirmed404():raw(JSON.stringify(ledgerResponse),status,'application/json')]});
  await p.click('check');
  assert.deepEqual(p.calls.map(c=>c.url),['/auth/me','/auth/me','/ledgers/'+ledger,'/auth/me','/auth/csrf','/ledger-invitations/accept','/auth/me','/ledgers/'+ledger]);
  assert.deepEqual(JSON.parse(p.calls[5].options.body),{token});
  if(status===200||status===404){
   assert.equal(p.storage.size,0);assert.match(p.el('message').textContent,status===200?/Windows版/:/参加できませんでした/);
  }else{
   assert.deepEqual(saved(p),{pending:{accountId:account,ledgerId:ledger}});
   const q=await page({storage:p.storage,hash:''});q.check(404);await q.click('check');
   assert.deepEqual(q.calls.map(c=>c.url),['/auth/me','/auth/me','/ledgers/'+ledger]);
   assert.equal(q.storage.size,0);assert.match(q.el('message').textContent,/参加できませんでした/);
  }
 });
}
const canonical=JSON.stringify(problem('invitation_used'));
const anomalous409=[
 ['旧形式',()=>raw(JSON.stringify({code:'invitation_used',message:'使用済み',field:null,latest:null,permissions:null}),409,'application/json')],
 ['誤ったHTTP',()=>raw(canonical,429)],['本文status不一致',()=>raw(canonical.replace('409','404'))],
 ['違うURI',()=>raw(canonical.replace(base,'https://example.test/#'))],
 ['別操作',()=>raw(JSON.stringify(problem('revision_conflict')))],
 ['認証共通',()=>raw(JSON.stringify({...problem('invitation_used'),type:'about:blank'}))],
 ['媒体不一致',()=>raw(canonical,409,'application/json')],['charset不正',()=>raw(canonical,409,'application/problem+json; charset=shift_jis')],
 ['本文なし',()=>raw(null,409,null)],['不正JSON',()=>raw('{')],
 ['titleなし',()=>raw(JSON.stringify({...problem('invitation_used'),title:undefined}))],
 ['detail null',()=>raw(JSON.stringify({...problem('invitation_used'),detail:null}))],
 ['status小数',()=>raw(canonical.replace('409','409.0'))],
 ['重複status',()=>raw(canonical.replace('"status":409','"status":409,"status":409'))],
 ['未知拡張重複',()=>raw(canonical.slice(0,-1)+',"ext":[{"k":1,"\\u006b":2}]}')],
 ['未知拡張不正Unicode',()=>raw(canonical.slice(0,-1)+',"ext":[{"k":"\\ud800"}]}')],
 ['未知拡張キー不正Unicode',()=>raw(canonical.slice(0,-1)+',"ext":{"\\ud800":0}}')],
 ['BOM',()=>raw('﻿'+canonical)],
 ['不正UTF8',()=>raw(Buffer.concat([Buffer.from(canonical.slice(0,-1)+',"ext":"'),Buffer.from([0xff]),Buffer.from('"}')]))],
 ...['field','latest','errors','permissions'].map(key=>[key+'の混入',()=>raw(JSON.stringify({...problem('invitation_used'),[key]:null}))])
];
const missing=JSON.stringify(problem('invitation_invalid',404));
const anomalous404=[
 ['旧404',()=>raw(JSON.stringify(legacyInvalid),404,'application/json')],
 ['旧404の媒体だけ変更',()=>raw(JSON.stringify(legacyInvalid),404)],
 ['404本文なし',()=>raw(null,404,null)],
 ['404別操作',confirmed404],
 ['404別URI',()=>raw(missing.replace(base,'https://example.test/#'),404)],
 ['404媒体',()=>raw(missing,404,'application/json')],
 ['404文字コード',()=>raw(missing,404,'application/problem+json; charset=shift_jis')],
 ['404本文status',()=>raw(missing.replace('"status":404','"status":409'),404)],
 ['404が409に誤着',()=>raw(missing,409)],
 ['409種別が404に誤着',()=>raw(JSON.stringify(problem('invitation_used',404)),404)],
 ['404重複キー',()=>raw(missing.replace('"status":404','"status":404,"status":404'),404)],
 ['404未知拡張不正Unicode',()=>raw(missing.slice(0,-1)+',"ext":["\\ud800"]}',404)],
 ['404禁止項目',()=>raw(JSON.stringify({...problem('invitation_invalid',404),permissions:null}),404)]
];
for(const [name,response] of [...anomalous409,...anomalous404])test('異常応答はpreview/初回accept/復旧acceptの記録を維持:'+name,async()=>{
 const p=await page({previewReply:response});assert.equal(saved(p).token,token);assert.equal(p.el('preview').hidden,false);
 const q=await page({acceptReply:response});await q.click('accept');assert.deepEqual(saved(q),{token,pending:{accountId:account,ledgerId:ledger}});
 const r=await page({pending:true,hash:'',acceptReply:response});r.check(404);await r.click('check');
 assert.deepEqual(saved(r),saved(q));assert.equal(r.calls.filter(c=>c.url.startsWith('/ledgers/')).length,1);
});
test('有効な未知拡張・code・入れ子の異なるキー集合は無視',async()=>{
 const p=await page({previewReply:()=>raw(JSON.stringify({...problem('invitation_used'),code:'invitation_revoked',extension:[{value:'😀'},{value:'{"x":0}'}]}),409,'Application/Problem+Json; charset="UTF-8"')});
 assert.equal(p.storage.size,0);assert.match(p.el('message').textContent,/使用済み/);
});
test('招待404の未知拡張・codeではなく固定URIを採用',async()=>{
 const p=await page({previewReply:()=>raw(JSON.stringify({...problem('invitation_invalid',404),code:'not_found',extra:{value:'😀'}}),404)});
 assert.equal(p.storage.size,0);
 assert.equal(p.el('message').textContent,'無効な招待です。');
});
for(const [name,response] of [
 ['本文なし',()=>raw(null,404,null)],['旧形式',()=>raw(JSON.stringify({code:'not_found'}),404,'application/json')],
 ['違うtype',()=>raw(JSON.stringify(problem('invitation_invalid',404)),404)],
 ['status不一致',()=>raw(JSON.stringify(problem('not_found',409)),404)],
 ['異常200',()=>raw(JSON.stringify({ledgerId:ledger}),200,'application/json')],
 ['異常200別対象',()=>raw(JSON.stringify({...ledgerResponse,ledgerId:account}),200,'application/json')],
 ['異常200役割',()=>raw(JSON.stringify({...ledgerResponse,role:'Unknown'}),200,'application/json')],
 ['異常200人物なし',()=>raw(JSON.stringify({...ledgerResponse,myPersonId:undefined}),200,'application/json')]
])test('個別GETの異常応答でacceptまたは終了しない:'+name,async()=>{
 const p=await page({pending:true,hash:'',checkReplies:[response]});await p.click('check');
 assert.deepEqual(saved(p),{token,pending:{accountId:account,ledgerId:ledger}});
 assert.deepEqual(p.calls.map(c=>c.url),['/auth/me','/auth/me','/ledgers/'+ledger]);
});
test('復旧中の本人変更をaccept直前に検出し送信しない',async()=>{
 const p=await page({pending:true,hash:'',checkReplies:[confirmed404],switchOnCall:(url,calls)=>url==='/auth/me'&&calls.length===4});
 await p.click('check');assert.deepEqual(p.calls.map(c=>c.url),['/auth/me','/auth/me','/ledgers/'+ledger,'/auth/me']);assert.equal(p.storage.size,0);
});
test('利用不能確定後の本人変更を再GET直前に検出し個別GETを送信しない',async()=>{
 const p=await page({pending:true,hash:'',checkReplies:[confirmed404],acceptReply:()=>confirmed409('invitation_used'),switchOnCall:(url,calls)=>url==='/auth/me'&&calls.length===7});
 await p.click('check');assert.equal(p.calls.length,7);assert.equal(p.calls.at(-1).url,'/auth/me');assert.equal(p.storage.size,0);
});

for(const [name,result] of [
 ['joined不足',{status:'joined',ledger:{ledgerId:ledger}}],
 ['joined別対象',{status:'joined',ledger:{...ledgerResponse,ledgerId:account}}],
 ['joined役割',{status:'joined',ledger:{...ledgerResponse,role:'Admin'}}],
 ['joined人物',{status:'joined',ledger:{...ledgerResponse,myPersonId:account}}],
 ['joined空名',{status:'joined',ledger:{...ledgerResponse,name:''}}],
 ['already_member不足',{status:'already_member',ledgerId:ledger}],
 ['already_member空白名',{status:'already_member',ledgerId:ledger,ledgerName:'　',expiresAtUtc:'2030-01-01T00:00:00Z'}],
 ['already_member期限不正',{status:'already_member',ledgerId:ledger,ledgerName:'家計簿',expiresAtUtc:'不正'}]
])test('acceptの不正成功応答では結果不明を保持:'+name,async()=>{
 const response=()=>raw(JSON.stringify(result),200,'application/json');
 const p=await page({acceptReply:response});await p.click('accept');assert.deepEqual(saved(p),{token,pending:{accountId:account,ledgerId:ledger}});
 const q=await page({pending:true,hash:'',acceptReply:response});q.check(404);await q.click('check');
 assert.deepEqual(saved(q),saved(p));
});
test('復旧acceptの正常200で参加完了・記録削除',async()=>{
 const p=await page({pending:true,hash:''});p.check(404);await p.click('check');assert.equal(p.storage.size,0);assert.match(p.el('message').textContent,/Windows版/);
});
test('既存参加の正常accept200で参加完了・記録削除',async()=>{
 const p=await page({acceptReply:()=>raw(JSON.stringify({status:'already_member',ledgerId:ledger,ledgerName:'家計簿',expiresAtUtc:'2030-01-01T00:00:00Z'}),200,'application/json')});
 await p.click('accept');assert.equal(p.storage.size,0);assert.match(p.el('message').textContent,/Windows版/);
});

for(const name of ['', '　', 'a'.repeat(101)])test('保存済み名称が不正ならpreview・個別GETを採用しない:'+name.length,async()=>{
 const p=await page({previewReply:()=>raw(JSON.stringify({status:'valid',ledgerId:ledger,ledgerName:name,expiresAtUtc:'2030-01-01T00:00:00Z'}),200,'application/json')});
 assert.equal(saved(p).token,token);assert.equal(p.el('accept').hidden,true);
 const q=await page({pending:true,hash:'',checkReplies:[()=>raw(JSON.stringify({...ledgerResponse,name}),200,'application/json')]});
 await q.click('check');assert.deepEqual(saved(q),{token,pending:{accountId:account,ledgerId:ledger}});
});
for(const state of [
 {token:[token]},{token:'a'.repeat(42)},{pending:{accountId:'0'.repeat(32),ledgerId:ledger}},
 {token,pending:{accountId:account,ledgerId:'0'.repeat(32)}},{token:null,pending:{accountId:account,ledgerId:ledger}}
])test('不正な一時保存を復元せず通信しない:'+JSON.stringify(state),async()=>{
 const p=await page({hash:'',storage:new Map([[storageKey,JSON.stringify(state)]])});assert.equal(p.calls.length,0);
 assert.equal(p.el('accept').hidden,true);assert.equal(p.el('check').hidden,true);
});
async function assertStopped(p){
 const count=p.calls.length;const moves=p.moves.length;
 assert.match(p.el('message').textContent,/参加処理を中止/);
 for(const id of ['preview','accept','check','back'])assert.equal(p.el(id).hidden,true,id);
 await Promise.all([p.click('check'),p.click('check'),p.click('accept')]);
 await p.click('preview');await p.click('back');
 assert.equal(p.calls.length,count);assert.equal(p.moves.length,moves);
}
for(const [failure,removeFails] of [[true,false],['once',false],['once',true],[true,true]])test('利用不能確定後の保存失敗は参加処理を停止し旧トークンを再送しない:'+failure+'/'+removeFails,async()=>{
 const p=await page({pending:true,hash:'',acceptReply:()=>confirmed409('invitation_used'),failTokenRemoval:failure,failRemove:removeFails,failClearWrite:removeFails});
 p.check(404);await p.click('check');
 assert.equal(p.calls.filter(c=>c.url.startsWith('/ledgers/')).length,1);
 assert.equal(p.calls.filter(c=>c.url.endsWith('/accept')).length,1);
 await assertStopped(p);
 if(failure==='once'){
  assert.deepEqual(saved(p),{pending:{accountId:account,ledgerId:ledger}});
  const q=await page({storage:p.storage,hash:''});q.check(404);await q.click('check');
  assert.deepEqual(q.calls.map(c=>c.url),['/auth/me','/auth/me','/ledgers/'+ledger]);
  assert.equal(q.storage.size,0);
 }else if(!removeFails){
  assert.equal(p.storage.size,0);
  const q=await page({storage:p.storage,hash:''});assert.equal(q.calls.length,0);
 }else{
  // 保存先の削除・上書きがともに失敗した場合は、このページでの通信停止を保証する。
  assert.deepEqual(saved(p),{token,pending:{accountId:account,ledgerId:ledger}});
 }
});
const joinedMessage='家計簿に参加しました。Windows版で家計簿を開いてください。';
const terminalCases=[
 ['初回accept成功',{},p=>p.click('accept'),joinedMessage,true],
 ['初回accept利用不能',{acceptReply:()=>confirmed409('invitation_used')},p=>p.click('accept'),'この招待リンクは使用済みです。',false],
 ['結果確認成功',{pending:true,hash:''},p=>p.click('check'),joinedMessage,true],
 ['別本人確認',{pending:true,hash:''},p=>{p.account(ledger);return p.click('check');},'元の操作と異なるアカウントです。元の操作を終了しました。',true],
 ['preview参加済み',{preview:'already_member'},async()=>{},'この家計簿には参加済みです。',true],
 ['preview利用不能',{previewReply:()=>confirmed409('invitation_expired')},async()=>{},'招待の期限が切れています。',false],
 ['未参加確定',{hash:'',checkReplies:[confirmed404]},p=>p.click('check'),'家計簿に参加できませんでした。',false]
];
for(const [name,options,trigger,expected,allowBack] of terminalCases)for(const failClearWrite of [false,true])test('確定結果は一時保存削除の成否と分けて表示:'+name+'/'+failClearWrite,async()=>{
 const preset=name==='未参加確定'?{storage:new Map([[storageKey,JSON.stringify({pending:{accountId:account,ledgerId:ledger}})]])}:{};
 const p=await page({...options,...preset,checkReplies:[...(options.checkReplies??[])],failRemove:true,failClearWrite});await trigger(p);
 assert.equal(p.el('message').textContent,failClearWrite?expected+'\n招待情報の一時保存を削除できません。操作を終了しました。':expected);
 for(const id of ['preview','accept','check'])assert.equal(p.el(id).hidden,true,id);
 assert.equal(p.el('back').hidden,failClearWrite||!allowBack);
 const count=p.calls.length;
 await Promise.all([p.click('check'),p.click('check'),p.click('accept')]);await p.click('preview');
 assert.equal(p.calls.length,count);
 await p.click('back');
 assert.deepEqual(p.moves,failClearWrite||!allowBack?[]:['/auth/login?settings']);
 if(failClearWrite)assert.ok(saved(p));
 else{
  assert.equal(saved(p),null);const q=await page({storage:p.storage,hash:''});assert.equal(q.calls.length,0);
 }
});
for(const failClearWrite of [false,true])test('戻る操作の旧記録無効化で遷移可否を区別:'+failClearWrite,async()=>{
 const p=await page({failRemove:true,failClearWrite});await p.click('back');
 if(failClearWrite){await assertStopped(p);assert.equal(saved(p).token,token);}
 else{
  assert.deepEqual(p.moves,['/auth/login?settings']);assert.equal(saved(p),null);
  const q=await page({storage:p.storage,hash:''});assert.equal(q.calls.length,0);
 }
});
test('初回送信前の一時保存失敗は再操作でも通信を進めない',async()=>{
 const p=await page({failWrite:true,hash:'',storage:new Map([[storageKey,JSON.stringify({token})]])});
 await p.click('accept');await assertStopped(p);assert.equal(p.calls.filter(c=>c.url.endsWith('/accept')).length,0);
});

const csrfPath='/auth/csrf', mePath='/auth/me', previewPath='/ledger-invitations/preview', acceptPath='/ledger-invitations/accept';
const identity={authUserId:account,displayName:'本人',isGlobalAdmin:false,expiresAtUtc:'2030-01-01T00:00:00Z',verifiedAtUtc:'2026-01-01T00:00:00Z'};
const nextToken='N'.repeat(43);
const requestUrls=p=>p.calls.map(c=>c.url);
const currentPending={token,pending:{accountId:account,ledgerId:ledger}};
const validJson=body=>raw(JSON.stringify(body),200,'application/json');
function pause(){
 let resolve,reject;
 const promise=new Promise((yes,no)=>{resolve=yes;reject=no;});
 return {promise,resolve,reject};
}
for(const route of [mePath,csrfPath]){
 for(const [name,body,media] of [
  ['媒体',JSON.stringify(route===mePath?identity:{token:'csrf',authUserId:account}),'text/plain'],
  ['BOM','\uFEFF'+JSON.stringify(route===mePath?identity:{token:'csrf',authUserId:account}),'application/json'],
  ['重複',JSON.stringify(route===mePath?identity:{token:'csrf',authUserId:account}).slice(0,-1)+',"ext":{"x":1,"x":2}}','application/json'],
  ['UTF-8',Buffer.concat([Buffer.from(JSON.stringify(route===mePath?identity:{token:'csrf',authUserId:account}).slice(0,-1)+',"ext":"'),Buffer.from([255]),Buffer.from('"}')]),'application/json']
 ])test('招待ページだけは本人・CSRF成功JSONも厳密に受信:'+route+'/'+name,async()=>{
  const p=await page({intercept:url=>url===route?raw(body,200,media):undefined});
  assert.deepEqual(requestUrls(p),route===mePath?[mePath]:[mePath,csrfPath]);
  assert.deepEqual(saved(p),{token});
  assert.equal(p.el('preview').hidden,false);
  assert.equal(p.el('accept').hidden,true);
 });
}

for(const [name,received] of [
 ['CSRF取得失敗',()=>{throw Error('offline');}],
 ['CSRF解析失敗',()=>raw('{"token":"csrf","token":"other"}',200,'application/json')],
 ['CSRF応答の型不正',()=>validJson({token:null})]
])test('参加直前の'+name+'は未送信のため結果不明を作らない',async()=>{
 let sending=false;
 const p=await page({intercept:url=>sending&&url===csrfPath?received():undefined});
 sending=true;
 await p.click('accept');
 assert.deepEqual(requestUrls(p),[mePath,csrfPath,previewPath,mePath,csrfPath]);
 assert.deepEqual(saved(p),{token});
 assert.equal(p.el('accept').hidden,false);
 assert.equal(p.el('check').hidden,true);
 assert.equal(p.el('back').hidden,false);
});
test('招待の確認はCSRFの本人に一致する場合だけ進む',async()=>{
 for(const result of [{token:'csrf'},{token:'csrf',authUserId:'invalid'},{token:'csrf',authUserId:ledger}]){
  const p=await page({intercept:url=>url===csrfPath?validJson(result):undefined});
  assert.equal(requestUrls(p).includes(previewPath),false);
  assert.equal(requestUrls(p).includes(acceptPath),false);
  assert.equal(p.el('preview').hidden,false);
  assert.deepEqual(saved(p),{token});
 }
});
test('新しい本人で招待を確認し直しても、再度明示するまでは参加しない',async()=>{
 let active=false;
 const p=await page({switchOnCall:url=>active&&url===csrfPath});
 active=true;
 await p.click('accept');
 assert.equal(requestUrls(p).filter(url=>url===acceptPath).length,0);
 assert.equal(requestUrls(p).filter(url=>url===previewPath).length,2);
 assert.deepEqual(saved(p),{token});
 assert.equal(p.el('accept').hidden,false);
 await p.click('accept');
 assert.equal(requestUrls(p).filter(url=>url===acceptPath).length,1);
 assert.equal(p.storage.size,0);
});
test('結果不明の招待はCSRFの本人を照合できるまで再送しない',async()=>{
 for(const [subject,changed] of [[undefined,false],[ledger,true]]){
  const p=await page({hash:'',pending:true,checkReplies:[confirmed404],
      intercept:url=>url===csrfPath?validJson({token:'csrf',authUserId:subject}):undefined});
  await p.click('check');
  assert.equal(requestUrls(p).includes(acceptPath),false);
  if(changed){
   assert.equal(p.storage.size,0);
   assert.match(p.el('message').textContent,/異なるアカウント/);
  }else{
   assert.deepEqual(saved(p),currentPending);
   assert.equal(p.el('check').hidden,false);
  }
 }
});
test('初回acceptの送信境界でのみ結果不明記録が確定し、送信途中は重複参加・戻る不可',async()=>{
 const wait=pause();
 let duringCsrf,duringAccept;
 const p=await page({intercept:(url,options,calls,storage)=>{
  if(url===csrfPath)duringCsrf=JSON.parse(storage.get(storageKey));
  if(url===acceptPath){
   duringAccept=JSON.parse(storage.get(storageKey));
   return wait.promise;
  }
 }});
 const work=p.click('accept');
 await flush();
 assert.deepEqual(duringCsrf,{token});
 assert.deepEqual(duringAccept,currentPending);
 assert.match(p.el('message').textContent,/参加処理中/);
 await p.click('accept');
 await p.click('back');
 assert.equal(p.moves.length,0);
 assert.equal(requestUrls(p).filter(url=>url===acceptPath).length,1);
 wait.reject(Error('lost'));
 await work;
 assert.deepEqual(saved(p),currentPending);
 assert.equal(p.el('check').hidden,false);
 assert.equal(p.el('back').hidden,false);
 await p.click('back');
 assert.equal(p.storage.size,0);
 assert.deepEqual(p.moves,['/auth/login?settings']);
});

// 受付時のHTTP拒否、認証フィルター、業務APIには異なる確定拒否形式がある。
const changedIdentity={code:'authentication_changed',message:'ログインを継続できません。',field:null,latest:null,permissions:null};
const authBoundaryHeaders={
 'Cache-Control':'no-store','Referrer-Policy':'no-referrer',
 'Permissions-Policy':'publickey-credentials-create=(self), publickey-credentials-get=(self)'
};
const authJson=(data,status)=>raw(JSON.stringify(data),status,'application/json; charset=utf-8');
for(const [name,response,login=false] of [
 ['401',()=>new Response(null,{status:401}),true],
 ['400 認証フィルター',()=>authJson({message:'入力を確認してください。'},400)],
 ['503 認証フィルター',()=>authJson({message:'時間をおいてやり直してください。'},503)],
 ['503 認証境界の本文なし',()=>new Response(null,{status:503,headers:authBoundaryHeaders})],
 ['429 HTML境界',()=>raw('<p>Too many requests</p>',429,'text/html')],
 ['429',()=>new Response(null,{status:429,headers:{'Retry-After':'12'}})],
 ['503',()=>raw(JSON.stringify(problem('store_unavailable',503)),503)]
]){
 test('初回の確定拒否はトークンのみ保持し自動再送しない:'+name,async()=>{
  const p=await page({acceptReply:response});
  await p.click('accept');
  assert.deepEqual(saved(p),{token});
  assert.equal(requestUrls(p).filter(url=>url===acceptPath).length,1);
  if(login)expectLogin(p);
  else{
   assert.equal(p.el('back').hidden,false);
   assert.equal(p.el('accept').hidden,false);
   if(name==='429')assert.match(p.el('message').textContent,/12秒/);
  }
 });
 test('結果不明の後続拒否では本人・対象・トークンの全記録を維持:'+name,async()=>{
  const p=await page({hash:'',pending:true,checkReplies:[confirmed404],acceptReply:response});
  await p.click('check');
  assert.deepEqual(requestUrls(p),[mePath,mePath,'/ledgers/'+ledger,mePath,csrfPath,acceptPath]);
  assert.deepEqual(saved(p),currentPending);
  if(login)expectLogin(p);
  else{
   assert.equal(p.el('check').hidden,false);
   assert.equal(p.el('back').hidden,false);
  }
 });
}
for(const [shape,serverError] of [
 ['about:blank',()=>raw(JSON.stringify({type:'about:blank',title:'Internal Server Error',status:500}),500)],
 ['本文なし',()=>new Response(null,{status:500})]
])test('参加の500と後続の確定503を区別し、明示確認だけで復旧:'+shape,async()=>{
 const memberPath='/ledgers/'+ledger;
 const unavailable=()=>raw(JSON.stringify(problem('store_unavailable',503)),503);
 const writes=[serverError,unavailable];
 const p=await page({acceptReply:()=>writes.shift()(),checkReplies:[serverError,confirmed404,()=>validJson(ledgerResponse)]});
 await p.click('accept');
 const first=[mePath,csrfPath,previewPath,mePath,csrfPath,acceptPath];
 assert.deepEqual(requestUrls(p),first);
 assert.deepEqual(saved(p),currentPending);
 assert.equal(p.el('accept').hidden,true);
 assert.equal(p.el('check').hidden,false);

 // 個別GETの失敗だけでは参加の成否を判断せず、同じtokenのacceptも自動送信しない。
 await p.click('check');
 const failedRead=[...first,mePath,memberPath];
 assert.deepEqual(requestUrls(p),failedRead);
 assert.deepEqual(saved(p),currentPending);

 await p.click('check');
 const refusedRetry=[...failedRead,mePath,memberPath,mePath,csrfPath,acceptPath];
 assert.deepEqual(requestUrls(p),refusedRetry);
 const accepts=p.calls.filter(c=>c.url===acceptPath);
 assert.equal(accepts[1].options.body,accepts[0].options.body);
 assert.deepEqual(JSON.parse(accepts[1].options.body),{token});
 assert.deepEqual(saved(p),currentPending);
 assert.equal(p.el('accept').hidden,true);
 assert.equal(p.el('check').hidden,false);

 await p.click('check');
 assert.deepEqual(requestUrls(p),[...refusedRetry,mePath,memberPath]);
 assert.equal(p.storage.size,0);
 assert.match(p.el('message').textContent,/Windows版/);
});
test('新しい招待を開いたら旧本人・家計簿・トークンを破棄し、新トークンでだけ確認',async()=>{
 const p=await page({pending:true,hash:'#token='+nextToken});
 assert.deepEqual(requestUrls(p),[mePath,csrfPath,previewPath]);
 assert.deepEqual(saved(p),{token:nextToken});
 assert.deepEqual(JSON.parse(p.calls.at(-1).options.body),{token:nextToken});
 assert.equal(p.el('accept').hidden,false);
});
test('preview時から本人が変わったら新しい本人でpreviewし次の明示操作でだけ参加',async()=>{
 const p=await page();
 p.account(ledger);
 await p.click('accept');
 assert.equal(requestUrls(p).filter(url=>url===previewPath).length,2);
 assert.equal(requestUrls(p).includes(acceptPath),false);
 assert.deepEqual(saved(p),{token});
 assert.equal(p.el('accept').hidden,false);
 await p.click('accept');
 assert.equal(requestUrls(p).filter(url=>url===acceptPath).length,1);
 assert.equal(p.storage.size,0);
});
test('結果不明復元時に本人が異なれば本人情報取得だけで旧操作を終了',async()=>{
 const p=await page({hash:'',pending:true,switchOnCall:url=>url===mePath});
 assert.deepEqual(requestUrls(p),[mePath]);
 assert.equal(p.storage.size,0);
 assert.equal(p.el('check').hidden,true);
 assert.match(p.el('message').textContent,/異なるアカウント/);
});
for(const status of [false,true])test('CSRF処理中の離脱とキャッシュ復帰では旧処理からacceptを送らない:'+status,async()=>{
 const wait=pause();
 let block=false,oldSignal;
 const p=await page({intercept:(url,options)=>{
  if(block&&url===csrfPath){
   block=false;
   oldSignal=options.signal;
   return wait.promise;
  }
 }});
 block=true;
 const old=p.click('accept');
 await flush();
 assert.deepEqual(saved(p),{token});
 await p.event('pagehide',{persisted:status});
 assert.equal(oldSignal.aborted,true);
 const count=p.calls.length;
 await p.event('pageshow',{persisted:status});
 wait.resolve(validJson({token:'late'}));
 await old;
 assert.deepEqual(requestUrls(p).slice(count),status?[mePath,csrfPath,previewPath]:[]);
 assert.deepEqual(saved(p),{token});
});
for(const late of ['success','rejection','error'])test('旧acceptの遅着は新リンクの通信・表示・保存・操作制限を変更しない:'+late,async()=>{
 const oldWait=pause(),newWait=pause();
 let newSignal,oldSignal;
 const p=await page({intercept:(url,options)=>{
  if(url===acceptPath){oldSignal=options.signal;return oldWait.promise;}
  if(url===previewPath&&JSON.parse(options.body).token===nextToken){newSignal=options.signal;return newWait.promise;}
 }});
 const old=p.click('accept');
 await flush();
 assert.deepEqual(saved(p),currentPending);
 const next=p.link('#token='+nextToken);
 await flush();
 assert.ok(newSignal&&!newSignal.aborted);
 assert.equal(oldSignal.aborted,true);
 const flags=()=>['accept','check','preview','back'].map(id=>[p.el(id).hidden,p.el(id).disabled]);
 const state=flags();
 const notice=p.el('message').textContent;
 if(late==='error')oldWait.reject(Error('late'));
 else oldWait.resolve(late==='success'?validJson({status:'joined',ledger:ledgerResponse}):confirmed409('invitation_used'));
 await old;
 assert.deepEqual(saved(p),{token:nextToken});
 assert.deepEqual(flags(),state);
 assert.equal(p.el('message').textContent,notice);
 await p.click('back');
 assert.deepEqual(p.moves,[]);
 newWait.resolve(validJson({status:'valid',ledgerId:ledger,ledgerName:'新規',expiresAtUtc:'2030-01-01T00:00:00Z'}));
 await next;
 assert.match(p.el('message').textContent,/新規/);
 assert.equal(p.el('accept').hidden,false);
 assert.deepEqual(saved(p),{token:nextToken});
});
test('結果不明復元の読取に失敗した時は元の記録を変更せず通信を止める',async()=>{
 const p=await page({hash:'',pending:true,broken:true});
 assert.deepEqual(requestUrls(p),[]);
 assert.deepEqual(saved(p),currentPending);
 await assertStopped(p);
});
for(const pending of [false,true])test('参加直前のCSRF 401はaccept未送信でログインに移り、以前の結果だけを保持:'+pending,async()=>{
 let failCsrf=false;
 const p=await page({hash:pending?'':'#token='+token,pending,checkReplies:[confirmed404],
  intercept:url=>failCsrf&&url===csrfPath?new Response(null,{status:401}):undefined});
 failCsrf=true;
 await p.click(pending?'check':'accept');
 expectLogin(p);
 assert.equal(requestUrls(p).includes(acceptPath),false);
 assert.deepEqual(saved(p),pending?currentPending:{token});
});
test('不正な新規リンクは旧結果不明を復元せず無効表示で終了',async()=>{
 const p=await page({hash:'#token=bad',pending:true});
 assert.deepEqual(requestUrls(p),[]);
 assert.equal(p.storage.size,0);
 assert.equal(p.el('message').textContent,'無効な招待です。');
 for(const id of ['back','preview','accept','check'])assert.equal(p.el(id).hidden,true);
});
test('結果不明復元後の戻るは本人・対象・トークンをすべて破棄し参加を再実行しない',async()=>{
 const p=await page({hash:'',pending:true});
 await p.click('back');
 assert.deepEqual(requestUrls(p),[mePath]);
 assert.equal(p.storage.size,0);
 assert.deepEqual(p.moves,['/auth/login?settings']);
});
for(const [name,response] of [
 ['401 廃止済みの業務エラー',()=>authJson(changedIdentity,401)],
 ['401重複キー',()=>raw(JSON.stringify(changedIdentity).slice(0,-1)+',"field":null}',401,'application/json')],
 ['401認証応答を404で受信',()=>authJson(changedIdentity,404)],
 ['401認証応答を429で受信',()=>authJson(changedIdentity,429)],
 ...[null,'text/html'].map(media=>['429に別問題のJSON（媒体'+(media??'なし')+'）',()=>new Response(Buffer.from(canonical),{status:429,headers:media?{'Content-Type':media}:{}})]),
 ['429認証応答のpermissions混入',()=>authJson({permissions:null},429)],
 ['400認証応答のmessageが非文字列',()=>authJson({message:42},400)],
 ['503認証応答のmessageなし',()=>authJson({},503)],
 ['503認証応答に409問題が混入',()=>authJson({message:'エラー',...problem('invitation_expired')},503)],
 ...[400,401,429,503].map(status=>['JSON形式の空本文'+status,()=>raw(null,status,'application/json')]),
 ...Object.keys(authBoundaryHeaders).map(name=>['空503:'+name+'なし',()=>{
  const headers={...authBoundaryHeaders};
  delete headers[name];
  return new Response(null,{status:503,headers});
 }]),
 ['認証ヘッダー付き503の本文が空でない',()=>new Response(new Uint8Array([32]),{status:503,headers:authBoundaryHeaders})]
])test('送信後の不正応答では確定拒否とせず、元の結果不明記録を維持：'+name,async()=>{
 for(const restoring of [false,true]){
  const p=await page({pending:restoring,hash:restoring?'':'#token='+token,checkReplies:[confirmed404],acceptReply:response});
  await p.click(restoring?'check':'accept');
  assert.deepEqual(requestUrls(p),restoring?[mePath,mePath,'/ledgers/'+ledger,mePath,csrfPath,acceptPath]
                                           :[mePath,csrfPath,previewPath,mePath,csrfPath,acceptPath]);
  assert.deepEqual(saved(p),currentPending);
  assert.deepEqual(p.moves,[]);
  assert.equal(p.el('check').hidden,false);
  assert.equal(p.el('accept').hidden,true);
 }
});


// 通信制限は実際の Response / ReadableStream で確認する。HTTPヘッダーとチャンクは独立に用意する。
const bodyLimit=16*1024*1024;
const joinedBody=JSON.stringify({status:'joined',ledger:ledgerResponse});
function chunkedReply(parts,headers,status=200){
 let reads=0,cancelled=false;
 const stream=new ReadableStream({
  pull(controller){
   if(reads===parts.length)controller.close();
   else controller.enqueue(parts[reads++]);
  },
  cancel(){cancelled=true;}
 },{highWaterMark:0});
 return {response:new Response(stream,{status,headers}),reads:()=>reads,cancelled:()=>cancelled};
}
for(const [name,excess,length] of [
 ['ちょうど16 MiB・Content-Lengthなし',0,null],
 ['1バイト超過・Content-Lengthなし',1,null],
 ['1バイト超過・宣言値が実際より小さい',1,'1']
])test('accept成功JSONの実バイト上限:'+name,async()=>{
 const first=Buffer.from(joinedBody);
 const parts=[first,Buffer.alloc(bodyLimit-first.length,32)];
 if(excess)parts.push(Buffer.from(' '),Buffer.from(' '));
 const headers={'Content-Type':'application/json'};
 if(length!==null)headers['Content-Length']=length;
 const body=chunkedReply(parts,headers);
 const p=await page({acceptReply:()=>body.response});
 await p.click('accept');
 if(excess){
  assert.deepEqual(saved(p),currentPending);
  assert.equal(body.cancelled(),true);
  assert.equal(body.reads(),3); // 上限を超えるチャンク以降は読まない。
  assert.equal(p.el('check').disabled,false);
 }else{
  assert.equal(p.storage.size,0);
  assert.match(p.el('message').textContent,/Windows版/);
 }
});
for(const [name,status,media,prefix] of [
 ['業務Problem',503,'application/problem+json',JSON.stringify(problem('store_unavailable',503))],
 ['非JSON境界',429,'text/html','<p>wait</p>']
])test('拒否応答も本文上限を超えたら初回の結果不明を保持:'+name,async()=>{
 const first=Buffer.from(prefix);
 const body=chunkedReply([first,Buffer.alloc(bodyLimit-first.length+1,32),Buffer.from(' ')],{'Content-Type':media},status);
 const p=await page({acceptReply:()=>body.response});
 await p.click('accept');
 assert.deepEqual(saved(p),currentPending);
 assert.equal(body.cancelled(),true);
 assert.equal(body.reads(),2);
});
for(const [name,headers] of [
 ['宣言長が上限超過',{'Content-Length':String(bodyLimit+1)}],
 ['圧縮指定',{'Content-Encoding':'gzip'}],
 ['複数の符号化指定',{'Content-Encoding':'gzip, identity'}]
])test('不正ヘッダーを本文読取前に拒否して取り消す:'+name,async()=>{
 const body=chunkedReply([Buffer.from(joinedBody)],{'Content-Type':'application/json',...headers});
 const p=await page({acceptReply:()=>body.response});
 await p.click('accept');
 assert.deepEqual(saved(p),currentPending);
 assert.equal(body.reads(),0);
 assert.equal(body.cancelled(),true);
});
test('本文なしの非圧縮境界429は確定拒否を維持',async()=>{
 const p=await page({acceptReply:()=>new Response(null,{status:429,headers:{'Content-Encoding':'identity','Content-Length':'0'}})});
 await p.click('accept');
 assert.deepEqual(saved(p),{token});
});

// 実時間を延ばさず、各要求用のタイムアウトだけを発火させる。ページ寿命との合成は標準実装。
function deadlines(){
 const armed=[];
 const signals={
  any:parts=>AbortSignal.any(parts),
  timeout(ms){
   assert.equal(ms,10_000);
   const limit=new AbortController();
   armed.push(limit);
   return limit.signal;
  }
 };
 return {signals,armed};
}
for(const [name,target,pending,phase] of [
 ['preview本文の期限では参加前のトークンだけ保持',previewPath,false,'body'],
 ['acceptヘッダーの期限では送信済み結果を保持',acceptPath,false,'headers'],
 ['accept本文の期限では送信済み結果を保持',acceptPath,false,'body'],
 ['復旧の個別GETで本文の期限を過ぎても再送しない','/ledgers/'+ledger,true,'body'],
 ['再試行acceptの本文期限で元記録を保持',acceptPath,true,'body']
])test(name,async()=>{
 const {signals,armed}=deadlines();
 let requestSignal,deadline,readStarted=false,cancelled=false;
 const p=await page({signals,pending,hash:pending?'':'#token='+token,checkReplies:[confirmed404],
  intercept:(url,{signal})=>{
   if(url!==target)return;
   requestSignal=signal;
   deadline=armed.at(-1);
   if(phase==='headers')return new Promise((_,reject)=>signal.addEventListener('abort',()=>reject(signal.reason),{once:true}));
   return new Response(new ReadableStream({
    pull(){readStarted=true;},
    cancel(){cancelled=true;}
   },{highWaterMark:0}),{headers:{'Content-Type':'application/json'}});
  }});
 const work=target===previewPath?null:p.click(pending?'check':'accept');
 await flush();
 assert.ok(requestSignal&&!requestSignal.aborted);
 assert.ok(deadline);
 assert.equal(readStarted,phase==='body');
 // deadlineはfetch時点で開始し、本文を読み始めても新設しない。
 assert.equal(armed.at(-1),deadline);
 deadline.abort(new DOMException('deadline','TimeoutError'));
 if(work)await work;
 await flush();
 assert.equal(requestSignal.aborted,true);
 assert.equal(cancelled,phase==='body');
 const action=target===previewPath?'preview':'check';
 assert.equal(p.el(action).hidden,false);
 assert.equal(p.el(action).disabled,false);
 assert.deepEqual(saved(p),target===previewPath?{token}:currentPending);
 assert.equal(requestUrls(p).filter(x=>x===acceptPath).length,target===acceptPath?1:0);
});
test('復旧の個別GETとacceptは独立した期限を持つ',async()=>{
 const {signals,armed}=deadlines(),timers=[];
 const p=await page({signals,hash:'',pending:true,checkReplies:[confirmed404],
  intercept:(url,options)=>{
   if(url==='/ledgers/'+ledger||url===acceptPath)timers.push({timer:armed.at(-1),signal:options.signal});
   if(url===acceptPath){
    assert.equal(timers.length,2);
    timers[0].timer.abort();
    assert.equal(timers[1].signal.aborted,false);
   }
  }});
 await p.click('check');
 assert.equal(timers.length,2);
 assert.notEqual(timers[0].timer,timers[1].timer);
 assert.equal(p.storage.size,0);
});
for(const pending of [false,true])test('acceptの本文途中で切断したら部分JSONを採用しない:'+pending,async()=>{
 let start=true;
 const p=await page({pending,hash:pending?'':'#token='+token,checkReplies:[confirmed404],acceptReply:()=>new Response(new ReadableStream({
  pull(controller){
   if(start){start=false;controller.enqueue(Buffer.from(joinedBody));}
   else controller.error(new TypeError('connection closed'));
  }
 },{highWaterMark:0}),{headers:{'Content-Type':'application/json'}})});
 await p.click(pending?'check':'accept');
 assert.deepEqual(saved(p),currentPending);
 assert.equal(p.el('check').hidden,false);
 assert.equal(requestUrls(p).filter(x=>x===acceptPath).length,1);
});

test('旧acceptが本文待ちの間に新リンクへ移ると読取を中断し、旧期限でも新しい招待を変更しない',async()=>{
 const {signals,armed}=deadlines();
 let oldDeadline,cancelled=false;
 const p=await page({signals,intercept:url=>{
  if(url!==acceptPath)return;
  oldDeadline=armed.at(-1);
  return new Response(new ReadableStream({
   start(controller){controller.enqueue(Buffer.from(joinedBody));},
   cancel(){cancelled=true;}
  }),{headers:{'Content-Type':'application/json'}});
 }});
 const old=p.click('accept');
 await flush();
 assert.deepEqual(saved(p),currentPending);
 await p.link('#token='+nextToken);
 await old;
 assert.equal(cancelled,true);
 const notice=p.el('message').textContent;
 oldDeadline.abort(new DOMException('late deadline','TimeoutError'));
 await flush();
 assert.deepEqual(saved(p),{token:nextToken});
 assert.equal(p.el('message').textContent,notice);
 assert.equal(p.el('accept').hidden,false);
 assert.equal(p.el('accept').disabled,false);
 assert.equal(requestUrls(p).filter(x=>x===acceptPath).length,1);
});

for(const target of [mePath,csrfPath])for(const phase of ['headers','body'])for(const pending of [false,true])
test('参加直前の認証要求の期限は送信前の記録を維持:'+target+'/'+phase+'/復旧='+pending,async()=>{
 const {signals,armed}=deadlines();
 let block=false,deadline,requestSignal,reading=false,cancelled=false;
 const p=await page({signals,pending,hash:pending?'':'#token='+token,checkReplies:[confirmed404],
  intercept:(url,{signal})=>{
   if(!block||url!==target)return;
   block=false;deadline=armed.at(-1);requestSignal=signal;
   if(phase==='headers')return new Promise((_,reject)=>signal.addEventListener('abort',()=>reject(signal.reason),{once:true}));
   return new Response(new ReadableStream({
    pull(){reading=true;},cancel(){cancelled=true;}
   },{highWaterMark:0}),{headers:{'Content-Type':'application/json'}});
  }});
 block=true;
 const work=p.click(pending?'check':'accept');
 await flush();
 assert.ok(deadline&&requestSignal&&!requestSignal.aborted);
 assert.equal(armed.at(-1),deadline);
 assert.equal(reading,phase==='body');
 assert.deepEqual(saved(p),pending?currentPending:{token});
 const calls=requestUrls(p);
 assert.equal(calls.includes(acceptPath),false);
 deadline.abort(new DOMException('deadline','TimeoutError'));
 await work;
 assert.equal(requestSignal.aborted,true);
 assert.equal(cancelled,phase==='body');
 assert.deepEqual(saved(p),pending?currentPending:{token});
 assert.deepEqual(requestUrls(p),calls);
 assert.deepEqual(p.moves,[]);
 const retry=pending?'check':target===mePath?'preview':'accept';
 assert.equal(p.el(retry).hidden,false);
 assert.equal(p.el(retry).disabled,false);
 await p.click(retry);
 if(retry==='preview'){
  assert.equal(requestUrls(p).includes(acceptPath),false);
  await p.click('accept');
 }
 // 本人確認の段階で停止した復旧では、改めて確認した404に対してのみ参加要求を送る。
 const after=requestUrls(p).slice(calls.length);
 if(pending)assert.deepEqual(after,target===mePath?[mePath,'/ledgers/'+ledger,mePath,csrfPath,acceptPath]:[mePath,'/ledgers/'+ledger]);
 else assert.equal(after.filter(url=>url===acceptPath).length,1);
 assert.equal(p.storage.size,0);
});

for(const target of [mePath,csrfPath])for(const timeout of [false,true])
test('認証401は本文終端を待ってログインへ、途中の期限なら元の結果不明を保持:'+target+'/'+timeout,async()=>{
 const {signals,armed}=deadlines();
 let block=false,body;
 const p=await page({signals,pending:true,hash:'',checkReplies:[confirmed404],intercept:url=>{
  if(!block||url!==target)return;
  block=false;
  return new Response(new ReadableStream({start(stream){body=stream;stream.enqueue(Buffer.from('denied'));}}),{status:401});
 }});
 block=true;
 const work=p.click('check');
 await flush();
 assert.ok(body);
 assert.deepEqual(p.moves,[]);
 if(timeout)armed.at(-1).abort(new DOMException('deadline','TimeoutError'));else body.close();
 await work;
 if(timeout){assert.deepEqual(p.moves,[]);assert.equal(p.el('check').hidden,false);}
 else expectLogin(p);
 assert.deepEqual(saved(p),currentPending);
 assert.equal(requestUrls(p).includes(acceptPath),false);
});

test('本人・CSRF・業務要求の期限は互いに独立し、業務のサイズ・符号化制限は認証に波及しない',async()=>{
 const {signals,armed}=deadlines(),timers=[];
 const p=await page({signals,intercept:(url,{signal})=>{
  const timer=armed.at(-1);
  assert.ok(timer&&!timers.includes(timer));
  timers.at(-1)?.abort();
  assert.equal(signal.aborted,false);
  timers.push(timer);
  if(url!==mePath&&url!==csrfPath)return;
  const json=JSON.stringify(url===mePath?identity:{token:'csrf',authUserId:account});
  return new Response(json,{headers:{'Content-Type':'application/json','Content-Encoding':'gzip','Content-Length':String(bodyLimit+1)}});
 }});
 await p.click('accept');
 assert.deepEqual(requestUrls(p),[mePath,csrfPath,previewPath,mePath,csrfPath,acceptPath]);
 assert.equal(timers.length,6);
 assert.equal(p.storage.size,0);
});

for(const target of [mePath,csrfPath])test('新リンク後の旧認証要求・旧期限は新しい参加操作を変更しない:'+target,async()=>{
 const {signals,armed}=deadlines(),late=pause();
 let block=false,oldDeadline,oldSignal;
 const p=await page({signals,intercept:(url,{signal})=>{
  if(block&&url===target){block=false;oldDeadline=armed.at(-1);oldSignal=signal;return late.promise;}
 }});
 block=true;
 const work=p.click('accept');
 await flush();
 assert.ok(oldDeadline&&oldSignal&&!oldSignal.aborted);
 await p.link('#token='+nextToken);
 assert.equal(oldSignal.aborted,true);
 const calls=requestUrls(p),message=p.el('message').textContent;
 oldDeadline.abort();
 late.resolve(new Response(null,{status:401}));
 await work;
 assert.deepEqual(p.moves,[]);
 assert.deepEqual(requestUrls(p),calls);
 assert.equal(calls.includes(acceptPath),false);
 assert.deepEqual(saved(p),{token:nextToken});
 assert.equal(p.el('message').textContent,message);
 assert.equal(p.el('accept').hidden,false);
 assert.equal(p.el('accept').disabled,false);
});

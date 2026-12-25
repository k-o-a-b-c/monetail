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
async function page({storage=new Map(),hash='#token='+token,pending=false,preview='valid',fail=false,logged=true,broken=false,previewFail=false,previewCode=null,invalidPreviewBody=false,acceptStatus=200,previewReply,acceptReply,checkReplies=[],switchOnCall,failTokenRemoval=false,failRemove=false,failWrite=false,failClearWrite=false}={}) {
 const elements=new Map(),calls=[],moves=[];let who=account,checkStatus=200,expiry='2030-01-01T00:00:00Z';
 if(pending)storage.set('monetail.ledgerInvitation',JSON.stringify({token,pending:{accountId:account,ledgerId:ledger}}));
 const el=id=>{if(!elements.has(id))elements.set(id,{hidden:false,textContent:'',disabled:false,handlers:{},addEventListener(n,f){this.handlers[n]=f;}});return elements.get(id);};
 const location={hash,search:'',origin:'https://monetail.example.test',assign(v){moves.push(v);}};
 const window={};Object.defineProperty(window,'localStorage',{get(){throw Error('forbidden');}});
 const sessionStorage={
  getItem(k){if(broken)throw Error();return storage.get(k)||null;},
  setItem(k,v){if(broken||failWrite||failClearWrite&&v==='null'||failTokenRemoval&&JSON.parse(v)?.pending&&!JSON.parse(v).token){if(failTokenRemoval==='once')failTokenRemoval=false;throw Error();}storage.set(k,v);},
  removeItem(k){if(broken||failRemove)throw Error();storage.delete(k);}
 };
 const reply=(status,data)=>raw(JSON.stringify(data),status,'application/json');
 const ctx=vm.createContext({window,document:{getElementById:el,querySelectorAll:()=>[]},location,history:{replaceState(a,b,url){assert.equal(url,'/ledger-invitation');location.hash='';}},sessionStorage,URL,URLSearchParams,Uint8Array,TextDecoder,atob,btoa,
 async fetch(url,options={}){assert.equal(location.hash,'');assert.ok(!url.includes(token));calls.push({url,options});if(switchOnCall?.(url,calls))who=ledger;
 if(url==='/auth/me')return reply(logged?200:401,{authUserId:who,displayName:'本人',isGlobalAdmin:false,expiresAtUtc:expiry,verifiedAtUtc:'2026-01-01T00:00:00Z'});
 if(url==='/auth/csrf')return reply(200,{token:'csrf'});
 if(url.endsWith('/preview') && previewFail)throw Error('offline');
 if(url.endsWith('/preview') && invalidPreviewBody)return raw(null,preview,null);
 if(url.endsWith('/preview') && previewReply)return previewReply();
 if(url.endsWith('/preview') && previewCode)return previewCode==='invitation_invalid'?invalid404():confirmed409(previewCode);
 if(url.endsWith('/preview'))return reply(typeof preview==='number'?preview:200,{status:preview,ledgerId:ledger,ledgerName:'<家計簿>',expiresAtUtc:'2030-01-01T00:00:00Z'});
 if(url.endsWith('/accept')){if(fail)throw Error('lost');if(acceptReply)return acceptReply();return reply(acceptStatus,{status:'joined',ledger:ledgerResponse});}
 if(checkReplies.length)return checkReplies.shift()();
 return checkStatus===404?confirmed404():reply(checkStatus,ledgerResponse);}});
 vm.runInContext(passkeyClient,ctx);
 vm.runInContext(fs.readFileSync(path.join(pages,'LedgerInvitation.js'),'utf8'),ctx);
 await flush();return {el,calls,moves,storage,click:async id=>{await el(id).handlers.click();await flush();},account(v){who=v;},expiry(v){expiry=v;},check(v){checkStatus=v;}};
}
test('参加は明示操作だけ、完了は同じ画面に継続表示しトークンを消す',async()=>{const p=await page();assert.equal(p.el('ledger-name').textContent,'<家計簿>');assert.equal(p.calls.filter(c=>c.url.endsWith('/accept')).length,0);await p.click('accept');assert.match(p.el('message').textContent,/Windows版/);assert.equal(p.storage.size,0);assert.equal(p.moves.length,0);});
test('参加済みはトークンを削除',async()=>{const p=await page({preview:'already_member'});assert.equal(p.storage.size,0);assert.equal(p.el('accept').hidden,true);});
for(const status of [400,404,409])test('状態だけでは利用不可と確定しない:'+status,async()=>{const p=await page({preview:status});assert.equal(saved(p).token,token);assert.equal(p.el('preview').hidden,false);assert.equal(p.el('accept').hidden,true);});
test('未ログインは秘密を持つタブでログインへ誘導し記録を保持',async()=>{const p=await page({logged:false});assert.equal(p.el('invitation-login').hidden,false);assert.equal(p.storage.size,1);assert.equal(p.calls.length,1);});
for(const form of ['N','D'])test('旧記録からの参加確認はUUIDを小文字Dで送り、結果不明・本人の照合を維持:'+form,async()=>{
 const id='abcdef21-dcba-4abc-8fed-0123456789ab';
 const storedId=(form==='N'?id.replaceAll('-',''):id).toUpperCase();
 const original={token,pending:{accountId:account.replaceAll('-',''),ledgerId:storedId}};
 const restore=()=>new Map([[storageKey,JSON.stringify(original)]]);
 const p=await page({storage:restore(),hash:'',checkReplies:[
  ()=>raw(JSON.stringify({...ledgerResponse,ledgerId:ledger}),200,'application/json'),
  ()=>raw(JSON.stringify({...ledgerResponse,ledgerId:id.toUpperCase()}),200,'application/json')
 ]});
 assert.deepEqual(p.calls,[]);
 await p.click('check');
 assert.deepEqual(p.calls.map(c=>c.url),['/auth/me','/ledgers/'+id]);
 assert.deepEqual(saved(p),original);
 await p.click('check');
 assert.deepEqual(p.calls.map(c=>c.url),['/auth/me','/ledgers/'+id,'/auth/me','/ledgers/'+id]);
 assert.equal(p.storage.size,0);
 assert.match(p.el('message').textContent,/Windows版/);
 const other=await page({storage:restore(),hash:''});
 other.account(ledger);
 await other.click('check');
 assert.deepEqual(other.calls.map(c=>c.url),['/auth/me']);
 assert.equal(other.storage.size,0);
 assert.match(other.el('message').textContent,/異なるアカウント/);
});
test('応答喪失を再読込しても自動preview・acceptせず本人GETで完了確認',async()=>{const p=await page({fail:true});await p.click('accept');const q=await page({storage:p.storage,hash:''});assert.equal(q.calls.length,0);await q.click('check');assert.deepEqual(q.calls.map(c=>c.url),['/auth/me','/ledgers/'+ledger]);assert.match(q.el('message').textContent,/Windows版/);assert.equal(q.storage.size,0);});
test('正常404は同じトークンでacceptを一度再送し、応答喪失は記録を維持',async()=>{
 const p=await page({pending:true,hash:'',fail:true});p.check(404);await p.click('check');
 assert.deepEqual(p.calls.map(c=>c.url),['/auth/me','/ledgers/'+ledger,'/auth/me','/auth/csrf','/ledger-invitations/accept']);
 assert.deepEqual(JSON.parse(p.calls.at(-1).options.body),{token});
 assert.equal(p.el('accept').hidden,true);assert.equal(p.el('check').hidden,false);assert.equal(saved(p).token,token);
});
for(const status of [401,503])test('確認失敗は結果不明のまま:'+status,async()=>{const p=await page({pending:true,hash:''});p.check(status);await p.click('check');assert.equal(p.storage.size,1);assert.equal(p.calls.length,2);});
test('別アカウントは元のGET・acceptを送らない',async()=>{const p=await page({pending:true,hash:''});p.account(ledger);await p.click('check');await p.click('accept');assert.ok(p.calls.every(c=>c.url==='/auth/me'));assert.equal(p.storage.size,0);});
test('preview後の別アカウントにも参加操作を引き継がない',async()=>{const p=await page();p.account(ledger);await p.click('accept');assert.equal(p.calls.filter(c=>c.url.endsWith('/accept')).length,0);});
test('保存不能ならAPIを呼ばずURLから秘密を除去',async()=>{const p=await page({broken:true});assert.equal(p.calls.length,0);assert.equal(p.el('accept').hidden,true);});
test('戻るは一時情報を消す',async()=>{const p=await page();await p.click('back');assert.equal(p.storage.size,0);assert.deepEqual(p.moves,['/auth/login']);});
for(const target of ['/ledger-invitation','/ledger-invitation?token=secret','https://wrong.example/ledger-invitation','/ledger-invitation#token','https://username@monetail.example.test/ledger-invitation'])test('固定の招待戻り先だけを追加:'+target,async()=>{let assigned;const ctx=vm.createContext({window:{},location:{origin:'https://monetail.example.test',search:'?returnUrl='+encodeURIComponent(target),assign(v){assigned=v;}},URL,URLSearchParams,Uint8Array,atob,btoa});vm.runInContext(passkeyClient.replace('/* additional-return-path */ null',JSON.stringify('/ledger-invitation')),ctx);assert.equal(ctx.window.AuthPasskeys.continueAuthorization(),target==='/ledger-invitation');if(assigned)assert.equal(assigned,'https://monetail.example.test/ledger-invitation');});

for(const logged of [true,false])test('通常の戻るはログイン状態別の文言で一時情報を削除:'+logged,async()=>{
 const p=await page({logged});assert.equal(p.el('back').hidden,false);
 assert.equal(p.el('back').textContent,logged?'ログイン情報に戻る':'ログイン画面に戻る');
 await p.click('back');assert.equal(p.storage.size,0);assert.deepEqual(p.moves,['/auth/login']);
});
for(const code of ['invitation_invalid','invitation_expired','invitation_used','invitation_revoked'])test('利用不可では戻るを含め操作を出さない:'+code,async()=>{
 const p=await page({preview:409,previewCode:code});
 assert.equal(p.el('message').textContent,code==='invitation_expired'?'招待の期限が切れています。':code==='invitation_used'?'この招待リンクは使用済みです。':'無効な招待です。');
 for(const id of ['back','preview','accept','check','invitation-login'])assert.equal(p.el(id).hidden,true,id);
 await p.click('back');assert.equal(p.moves.length,0);assert.equal(p.storage.size,0);
});
test('通常の通信失敗では確認再試行と通常の戻るを維持',async()=>{
 const p=await page({previewFail:true});assert.equal(p.el('preview').hidden,false);assert.equal(p.el('back').hidden,false);assert.equal(p.storage.size,1);
});
test('別アカウントは記録を破棄して操作終了、401なら元の本人だけが明示確認を再開',async()=>{
 const p=await page({pending:true,hash:''});p.account(ledger);
 await p.click('check');assert.equal(p.el('invitation-login').hidden,true);
 assert.equal(p.el('back').hidden,false);assert.equal(p.el('back').textContent,'アカウント設定に戻る');
 await p.click('accept');assert.equal(p.storage.size,0);assert.ok(p.calls.every(c=>c.url==='/auth/me'));
 const html=fs.readFileSync(path.join(pages,'LedgerInvitation.html'),'utf8');assert.ok(html.includes('id="invitation-login" href="/auth/login?returnUrl=%2Fledger-invitation"'));
 const loggedOut=await page({pending:true,hash:'',logged:false});const saved=loggedOut.storage.get(storageKey);
 assert.equal(loggedOut.calls.length,0);await loggedOut.click('check');
 assert.equal(loggedOut.el('invitation-login').hidden,false);assert.equal(loggedOut.storage.get(storageKey),saved);
 const restored=await page({storage:loggedOut.storage,hash:''});assert.equal(restored.calls.length,0);await restored.click('check');
 assert.deepEqual(restored.calls.map(c=>c.url),['/auth/me','/ledgers/'+ledger]);assert.equal(restored.storage.size,0);assert.match(restored.el('message').textContent,/Windows版/);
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
 assert.equal(p.el('message').textContent,'ログインしてください。');assert.equal(p.storage.size,1);
});
for(const acceptStatus of [400,401,409,503])test('参加エラーは結果不明の記録を保持:'+acceptStatus,async()=>{
 const p=await page({acceptStatus});await p.click('accept');
 assert.equal(p.el('message').textContent,acceptStatus===401?'ログインしてから参加状況を確認してください。':'参加できたか確認できませんでした。');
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
  assert.deepEqual(p.calls.map(c=>c.url),['/auth/me','/ledgers/'+ledger,'/auth/me','/auth/csrf','/ledger-invitations/accept','/auth/me','/ledgers/'+ledger]);
  assert.deepEqual(JSON.parse(p.calls[4].options.body),{token});
  if(status===200||status===404){
   assert.equal(p.storage.size,0);assert.match(p.el('message').textContent,status===200?/Windows版/:/参加できませんでした/);
  }else{
   assert.deepEqual(saved(p),{pending:{accountId:account,ledgerId:ledger}});
   const q=await page({storage:p.storage,hash:''});q.check(404);await q.click('check');
   assert.deepEqual(q.calls.map(c=>c.url),['/auth/me','/ledgers/'+ledger]);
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
 assert.deepEqual(p.calls.map(c=>c.url),['/auth/me','/ledgers/'+ledger]);
});
test('復旧中の本人変更をaccept直前に検出し送信しない',async()=>{
 const p=await page({pending:true,hash:'',checkReplies:[confirmed404],switchOnCall:(url,calls)=>url==='/auth/me'&&calls.length===3});
 await p.click('check');assert.deepEqual(p.calls.map(c=>c.url),['/auth/me','/ledgers/'+ledger,'/auth/me']);assert.equal(p.storage.size,0);
});
test('利用不能確定後の本人変更を再GET直前に検出し個別GETを送信しない',async()=>{
 const p=await page({pending:true,hash:'',checkReplies:[confirmed404],acceptReply:()=>confirmed409('invitation_used'),switchOnCall:(url,calls)=>url==='/auth/me'&&calls.length===6});
 await p.click('check');assert.equal(p.calls.length,6);assert.equal(p.calls.at(-1).url,'/auth/me');assert.equal(p.storage.size,0);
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
 for(const id of ['preview','accept','check','back','invitation-login'])assert.equal(p.el(id).hidden,true,id);
 await Promise.all([p.click('check'),p.click('check'),p.click('accept')]);
 await p.click('preview');await p.click('back');
 assert.equal(p.calls.length,count);assert.equal(p.moves.length,moves);
}
for(const [failure,removeFails] of [[true,false],['once',false],['once',true],[true,true]])test('利用不能確定後の保存失敗は参加処理を停止し旧トークンを再送しない:'+failure+'/'+removeFails,async()=>{
 const p=await page({pending:true,hash:'',acceptReply:()=>confirmed409('invitation_used'),failTokenRemoval:failure,failRemove:removeFails});
 p.check(404);await p.click('check');
 assert.equal(p.calls.filter(c=>c.url.startsWith('/ledgers/')).length,1);
 assert.equal(p.calls.filter(c=>c.url.endsWith('/accept')).length,1);
 await assertStopped(p);
 if(failure==='once'){
  assert.deepEqual(saved(p),{pending:{accountId:account,ledgerId:ledger}});
  const q=await page({storage:p.storage,hash:''});q.check(404);await q.click('check');
  assert.deepEqual(q.calls.map(c=>c.url),['/auth/me','/ledgers/'+ledger]);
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
 for(const id of ['preview','accept','check','invitation-login'])assert.equal(p.el(id).hidden,true,id);
 assert.equal(p.el('back').hidden,failClearWrite||!allowBack);
 const count=p.calls.length;
 await Promise.all([p.click('check'),p.click('check'),p.click('accept')]);await p.click('preview');
 assert.equal(p.calls.length,count);
 await p.click('back');
 assert.deepEqual(p.moves,failClearWrite||!allowBack?[]:['/auth/login']);
 if(failClearWrite)assert.ok(saved(p));
 else{
  assert.equal(saved(p),null);const q=await page({storage:p.storage,hash:''});assert.equal(q.calls.length,0);
 }
});
for(const failClearWrite of [false,true])test('戻る操作の旧記録無効化で遷移可否を区別:'+failClearWrite,async()=>{
 const p=await page({failRemove:true,failClearWrite});await p.click('back');
 if(failClearWrite){await assertStopped(p);assert.equal(saved(p).token,token);}
 else{
  assert.deepEqual(p.moves,['/auth/login']);assert.equal(saved(p),null);
  const q=await page({storage:p.storage,hash:''});assert.equal(q.calls.length,0);
 }
});
test('初回送信前の一時保存失敗は再操作でも通信を進めない',async()=>{
 const p=await page({failWrite:true,hash:'',storage:new Map([[storageKey,JSON.stringify({token})]])});
 await p.click('accept');await assertStopped(p);assert.equal(p.calls.filter(c=>c.url.endsWith('/accept')).length,0);
});

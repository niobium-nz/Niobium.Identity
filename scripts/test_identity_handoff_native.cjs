"use strict";
const test=require("node:test");
const assert=require("node:assert/strict");
const {selectDeploymentReceipt,REFUSAL}=require("./identity_handoff_native.cjs");
const REPO="niobium-nz/Niobium.Identity", source="a".repeat(40);
const API="https://api.github.com/repos/"+REPO;
const runId=123, attempt=2, jobId=45, artifactId=67, deploymentId=89;
const jobUrl="https://github.com/"+REPO+"/actions/runs/"+runId+"/job/"+jobId;

function fixture() {
  const state={
    main:{name:"main",protected:true,commit:{sha:source}},
    run:{id:runId,run_attempt:attempt,head_sha:source,head_branch:"main",
      path:".github/workflows/azure-deploy.yml",event:"push",status:"completed",conclusion:"success",
      run_started_at:"2027-01-02T00:00:00Z",updated_at:"2027-01-02T00:10:00Z",
      repository:{id:9,full_name:REPO},head_repository:{id:9,full_name:REPO}},
    jobs:{total_count:1,jobs:[{id:jobId,run_id:runId,head_sha:source,run_attempt:attempt,
      html_url:jobUrl,status:"completed",conclusion:"success",steps:[
        {name:"Publish",number:3,status:"completed",conclusion:"success"},
        {name:"Upload exact successful TEST deployment receipt",number:4,status:"completed",conclusion:"success"}]}]},
    artifact:{id:artifactId,name:"identity-v2-deployment-"+runId+"-"+attempt+"-"+source,
      expired:false,size_in_bytes:512,digest:"sha256:"+"b".repeat(64),
      workflow_run:{id:runId,head_sha:source,head_branch:"main",repository_id:9,head_repository_id:9}},
    deployments:[{id:deploymentId,environment:"test",sha:source,created_at:"2027-01-02T00:01:00Z",repository_url:API,url:API+"/deployments/"+deploymentId}],
    statuses:[{id:99,environment:"test",state:"success",log_url:jobUrl,target_url:jobUrl,created_at:"2027-01-02T00:02:00Z",repository_url:API,deployment_url:API+"/deployments/"+deploymentId,url:API+"/deployments/"+deploymentId+"/statuses/99"}],
    reads:[]
  };
  const get=(name,verify=()=>{})=>async args=>{
    state.reads.push(name); assert.equal(args.owner,"niobium-nz");assert.equal(args.repo,"Niobium.Identity");verify(args);
    return {data:structuredClone(state[name])};
  };
  state.artifacts={total_count:1,artifacts:[structuredClone(state.artifact)]};
  const github={rest:{repos:{
    getBranch:get("main",a=>assert.equal(a.branch,"main")),
    listDeployments:get("deployments",a=>assert.equal(a.environment,"test")),
    listDeploymentStatuses:get("statuses",a=>assert.equal(a.deployment_id,deploymentId)),
  },actions:{
    getWorkflowRun:get("run",a=>assert.equal(a.run_id,runId)),
    listJobsForWorkflowRunAttempt:get("jobs",a=>{assert.equal(a.run_id,runId);assert.equal(a.attempt_number,attempt);}),
    listWorkflowRunArtifacts:get("artifacts",a=>assert.equal(a.run_id,runId)),
    getArtifact:get("artifact",a=>assert.equal(a.artifact_id,artifactId)),
  }}};
  const context={repo:{owner:"niobium-nz",repo:"Niobium.Identity"},ref:"refs/heads/main",
    eventName:"workflow_dispatch",sha:source,runId:999};
  return {state,github,context,requestedRun:String(runId)};
}

test("exact current main run/attempt, unique successful named job and active native deployment",async()=>{
  const f=fixture(), result=await selectDeploymentReceipt(f);
  assert.deepEqual(result,{schema:1,repository:REPO,source,run:String(runId),attempt:String(attempt),
    job:String(jobId),deployment:String(deploymentId),deploymentStatus:"99",artifact:String(artifactId),
    size:512,digest:"b".repeat(64)});
  assert.ok(Object.isFrozen(result));
  assert.deepEqual(f.state.reads,["main","run","jobs","artifacts","artifact","deployments","statuses","run","main","deployments","statuses","run","main"]);
});
test("manual text cannot substitute source/run or native receipt",async()=>{
  for(const change of [
    f=>{f.context.ref="refs/heads/other";}, f=>{f.context.eventName="push";},
    f=>{f.requestedRun="00123";}, f=>{f.requestedRun="999";},
    f=>{f.state.main.commit.sha="c".repeat(40);},
    f=>{f.state.main.protected=false;},f=>{delete f.state.main.protected;},f=>{f.state.main.name="other";}, f=>{f.state.run.head_repository.id=10;},
    f=>{f.state.run.path="other.yml";}, f=>{f.state.run.head_branch="feature/other";},
    f=>{f.state.run.conclusion="failure";}, f=>{f.state.run.head_sha="c".repeat(40);},
  ]){
    const f=fixture();change(f);await assert.rejects(selectDeploymentReceipt(f),{message:REFUSAL});
  }
});
test("missing, duplicate, stale and failed native job or steps refuse",async()=>{
  for(const change of [
    f=>{f.state.jobs.total_count=2;},
    f=>{f.state.jobs.jobs[0].run_attempt=1;},
    f=>{f.state.jobs.jobs[0].status="in_progress";},
    f=>{f.state.jobs.jobs[0].steps[0].conclusion="skipped";},
    f=>{f.state.jobs.jobs[0].steps[1].number=2;},
    f=>{f.state.jobs.jobs[0].steps.push({name:"unrelated",number:3,status:"completed",conclusion:"success"});},
    f=>{f.state.jobs.jobs[0].steps.pop();},
    f=>{f.state.jobs.jobs.push({...f.state.jobs.jobs[0],id:46});f.state.jobs.total_count=2;},
  ]){
    const f=fixture();change(f);await assert.rejects(selectDeploymentReceipt(f),{message:REFUSAL});
  }
});
test("artifact expected native metadata and current deployment cannot be replaced",async()=>{
  for(const change of [
    f=>{f.state.artifact.expired=true;}, f=>{f.state.artifact.digest="sha256:"+"e".repeat(64);},
    f=>{f.state.artifact.size_in_bytes=65536;}, f=>{f.state.artifact.workflow_run.id=124;},
    f=>{f.state.artifacts.artifacts[0].name="old-v1";},
    f=>{f.state.deployments.push({id:90,environment:"test",sha:"c".repeat(40)});},
    f=>{f.state.statuses[0].state="failure";}, f=>{f.state.statuses[0].log_url="https://example.invalid";},
    f=>{delete f.state.statuses[0].log_url;delete f.state.statuses[0].target_url;},
  ]){
    const f=fixture();change(f);await assert.rejects(selectDeploymentReceipt(f),{message:REFUSAL});
  }
});
test("current source or run attempt changing during native selection refuses",async()=>{
  for(const kind of ["run","main","protection"]){
    const f=fixture();const group=kind==="run"?f.github.rest.actions:f.github.rest.repos;
    const method=kind==="run"?"getWorkflowRun":"getBranch";
    const original=group[method];let count=0;
    group[method]=async args=>{
      const result=await original(args);
      if(++count===2){
        if(kind==="run") result.data.run_attempt++;
        else if(kind==="main") result.data.commit.sha="d".repeat(40);
        else result.data.protected=false;
      }
      return result;
    };
    await assert.rejects(selectDeploymentReceipt(f),{message:REFUSAL});
  }
});


test("native chronological currentness must not sort opaque IDs or accept foreign parent",async()=>{
  for(const change of [
    f=>{f.state.deployments.unshift({...f.state.deployments[0],id:10,sha:"b".repeat(40),url:API+"/deployments/10",created_at:"2027-01-02T00:03:00Z"});},
    f=>{f.state.statuses.unshift({...f.state.statuses[0],id:10,url:API+"/deployments/"+deploymentId+"/statuses/10",created_at:"2027-01-02T00:03:00Z",state:"inactive"});},
    f=>{f.state.statuses.push({...f.state.statuses[0],id:100,url:API+"/deployments/"+deploymentId+"/statuses/100"});},
    f=>{f.state.statuses[0].deployment_url=API+"/deployments/10";},
    f=>{delete f.state.statuses[0].deployment_url;},
    f=>{f.state.deployments[0].created_at="2027-01-01T23:59:00Z";},
    f=>{f.state.statuses[0].created_at="2027-01-02T00:11:00Z";},
    f=>{f.state.statuses[0].created_at="2027-01-02T00:00:30Z";},
  ]){
    const f=fixture();change(f);await assert.rejects(selectDeploymentReceipt(f),{message:REFUSAL});
  }
  const f=fixture();f.state.statuses.push({...f.state.statuses[0],id:1000,url:API+"/deployments/"+deploymentId+"/statuses/1000",created_at:"2027-01-02T00:01:30Z",state:"pending"});
  assert.equal((await selectDeploymentReceipt(f)).deploymentStatus,"99");
});

test("native current deployment, status and complete page remain exact on final fence",async()=>{
  for(const method of ["listDeployments","listDeploymentStatuses"]){
    for(const mode of ["drift","page"]){
      const f=fixture();let count=0;const original=f.github.rest.repos[method];
      f.github.rest.repos[method]=async args=>{const result=await original(args);if(++count===2){
        if(mode==="page")result.headers={link:"invented-next"};else result.data[0].created_at="2027-01-02T00:03:00Z";
      }return result;};
      await assert.rejects(selectDeploymentReceipt(f),{message:REFUSAL});
    }
  }
});

function pages(f, kind, count=154, change=()=>{}) {
  const original=f.state[kind][0], rows=Array.from({length:count},(_,i)=>{const id=original.id+i;return {...original,id,url:kind==="deployments"?API+"/deployments/"+id:API+"/deployments/"+deploymentId+"/statuses/"+id,created_at:new Date(Date.parse(original.created_at)-i*1000).toISOString().replace(".000Z","Z")};});
  const method=kind==="deployments"?"listDeployments":"listDeploymentStatuses", suffix=kind==="deployments"?"/deployments":"/deployments/"+deploymentId+"/statuses", filters=kind==="deployments"?"environment=test&":"";
  let reads=0; f.github.rest.repos[method]=async args=>{
    assert.equal(args.per_page,100);assert.equal(args.owner,"niobium-nz");assert.equal(args.repo,"Niobium.Identity");const page=args.page;
    const last=Math.ceil(rows.length/100), link=(p,rel)=>`<https://api.github.com/repositories/9${suffix}?${filters}per_page=100&page=${p}>; rel="${rel}"`;
    const links=[];if(page>1)links.push(link(page-1,"prev"),link(1,"first"));if(page<last)links.push(link(page+1,"next"),link(last,"last"));
    const reply={data:structuredClone(rows.slice((page-1)*100,page*100)),headers:links.length?{link:links.join(", ")}: {}};
    change(reply,page,++reads,rows);return reply;
  };
}
test("complete native 154-row chronological deployment history spans fixed pages and repeats",async()=>{
  const f=fixture();pages(f,"deployments");const result=await selectDeploymentReceipt(f);assert.equal(result.deployment,String(deploymentId));
  const full=fixture();pages(full,"deployments",100);assert.equal((await selectDeploymentReceipt(full)).deployment,String(deploymentId));
  const s=fixture();s.state.statuses[0].created_at="2027-01-02T00:08:00Z";pages(s,"statuses",154);assert.equal((await selectDeploymentReceipt(s)).deploymentStatus,"99");
});
test("native pagination refuses alternate host/path, invalid links, missing/truncated/duplicate or changed pages",async()=>{
  for(const change of [
    (r,p)=>{if(p===1)r.headers.link=r.headers.link.replace("api.github.com","example.invalid");},
    (r,p)=>{if(p===1)r.headers.link=r.headers.link.replace("environment=test","environment=prod");},
    (r,p)=>{if(p===1)r.headers.link=r.headers.link.replace("page=2>; rel=\"next\"","page=3>; rel=\"next\"");},
    (r,p)=>{if(p===1)r.data.pop();},
    (r,p)=>{if(p===2)r.data=[];},
    (r,p)=>{if(p===2)r.headers={};},
    (r,p,n,rows)=>{if(p===2)r.data[0]=rows[99];},
    (r,p,n)=>{if(p===2&&n===4)r.data[0].sha="f".repeat(40);},
  ]){const f=fixture();pages(f,"deployments",154,change);await assert.rejects(selectDeploymentReceipt(f),{message:REFUSAL});}
});

 test("protected source or latest run changing on the last second-pass page refuses",async()=>{
  for(const change of [f=>{f.state.main.commit.sha="f".repeat(40);},f=>{f.state.run.run_attempt++;}]){
    const f=fixture();pages(f,"deployments",154,(reply,page,reads)=>{if(page===2&&reads===4)change(f);});
    await assert.rejects(selectDeploymentReceipt(f),{message:REFUSAL});
  }
 });

"use strict";
const test=require("node:test");
const assert=require("node:assert/strict");
const {selectDeploymentReceipt,REFUSAL}=require("./identity_handoff_native.cjs");
const REPO="niobium-nz/Niobium.Identity", source="a".repeat(40);
const runId=123, attempt=2, jobId=45, artifactId=67, deploymentId=89;
const jobUrl="https://github.com/"+REPO+"/actions/runs/"+runId+"/job/"+jobId;

function fixture() {
  const state={
    main:{name:"main",protected:true,commit:{sha:source}},
    run:{id:runId,run_attempt:attempt,head_sha:source,head_branch:"main",
      path:".github/workflows/azure-deploy.yml",event:"push",status:"completed",conclusion:"success",
      repository:{id:9,full_name:REPO},head_repository:{id:9,full_name:REPO}},
    jobs:{total_count:1,jobs:[{id:jobId,run_id:runId,head_sha:source,run_attempt:attempt,
      html_url:jobUrl,status:"completed",conclusion:"success",steps:[
        {name:"Publish",number:3,status:"completed",conclusion:"success"},
        {name:"Upload exact successful TEST deployment receipt",number:4,status:"completed",conclusion:"success"}]}]},
    artifact:{id:artifactId,name:"identity-v2-deployment-"+runId+"-"+attempt+"-"+source,
      expired:false,size_in_bytes:512,digest:"sha256:"+"b".repeat(64),
      workflow_run:{id:runId,head_sha:source,head_branch:"main",repository_id:9,head_repository_id:9}},
    deployments:[{id:deploymentId,environment:"test",sha:source}],
    statuses:[{id:99,environment:"test",state:"success",log_url:jobUrl,target_url:jobUrl}],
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
  assert.deepEqual(f.state.reads,["main","run","jobs","artifacts","artifact","deployments","statuses","run","main"]);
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

"use strict";
// Future read-only owning-workflow adapter. Tests supply a fictional github.
// No status writes, deployment, credentials, notification or artifact download here.
const REPO = "niobium-nz/Niobium.Identity";
const API = "https://api.github.com/repos/" + REPO;
const PATH = ".github/workflows/azure-deploy.yml";
const MAX_ZIP = 16384;
const PAGE_SIZE = 100, MAX_PAGES = 32;
const REFUSAL = "Identity TEST deployment receipt selection refused.";
const positive = x => Number.isSafeInteger(x) && x > 0;
const sha = x => typeof x === "string" && x.length===40 && /^[0-9a-f]{40}$/.test(x);
const digest = x => typeof x === "string" && x.length===71 && /^sha256:[0-9a-f]{64}$/.test(x);
function requireValue(ok) { if (!ok) throw new Error(REFUSAL); }
function exactRows(body, field, max) {
  requireValue(body && Array.isArray(body[field]) && Number.isSafeInteger(body.total_count) &&
    body.total_count === body[field].length && body[field].length <= max);
  return body[field];
}
function exactJobLink(run, job) {
  return [
    "https://github.com/" + REPO + "/actions/runs/" + run + "/job/" + job,
    "https://github.com/" + REPO + "/runs/" + run + "/jobs/" + job,
  ];
}
function successStep(rows, name) {
  const matches=rows.filter(row=>row && row.name===name);
  requireValue(matches.length===1 && positive(matches[0].number) &&
    matches[0].status==="completed" && matches[0].conclusion==="success");
  return matches[0].number;
}
function protectedMain(main,source) {
  return main?.name==="main" && main.protected===true && main.commit?.sha===source;
}
function nativeRun(run, runId, source) {
  requireValue(run && run.id===runId && positive(run.run_attempt) &&
    run.head_sha===source && run.head_branch==="main" && run.path===PATH &&
    ["push","workflow_dispatch"].includes(run.event) &&
    run.status==="completed" && run.conclusion==="success" &&
    run.repository?.full_name===REPO && run.head_repository?.full_name===REPO &&
    positive(run.repository.id) && run.repository.id===run.head_repository.id);
  requireValue(nativeClock(run.run_started_at)<=nativeClock(run.updated_at));
  return run.run_attempt;
}
function nativeClock(value) {
  requireValue(typeof value==="string" && value.length===20 && /^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$/.test(value)
    && Number.isFinite(Date.parse(value)) && new Date(value).toISOString()===value.slice(0,-1)+".000Z");
  return Date.parse(value);
}
function boundedNativeList(value,max) {
  // Native API ordering, not opaque numeric ID ordering, determines current.
  // Reject incomplete/ambiguous chronological pages rather than sorting.
  requireValue(Array.isArray(value) && value.length>0 && value.length<=max &&
    value.every(row=>row && positive(row.id)) && new Set(value.map(row=>row.id)).size===value.length);
  const times=value.map(row=>nativeClock(row.created_at));
  requireValue(times.every((time,i)=>i===0||times[i-1]>time));
  return value;
}
function nativeDeployment(deployments,statuses,source,run,job) {
  requireValue(deployments.every(row=>row.environment==="test" && row.repository_url===API && row.url===API+"/deployments/"+row.id));
  const current=deployments[0];
  requireValue(current.sha===source && nativeClock(current.created_at)>=nativeClock(run.run_started_at));
  requireValue(statuses.every(row=>row.deployment_url===current.url && row.repository_url===API
    && row.url===current.url+"/statuses/"+row.id && nativeClock(row.created_at)>=nativeClock(current.created_at)));
  const status=statuses[0],links=[status.log_url,status.target_url].filter(x=>x!==undefined && x!==null && x!=="");
  requireValue(status.state==="success" && status.environment==="test" && nativeClock(status.created_at)<=nativeClock(run.updated_at)
    && links.length>0 && links.every(link=>link===job.html_url));
  return {current,status};
}
// Use the fixed native endpoint and explicit page numbers, never a Link URL
// as a request target. Validate the native pagination coordinates and retain
// every row; incomplete, ambiguous or over-bound history refuses.
function pagination(reply, page, repositoryId, suffix, filters) {
  const header=reply.headers?.link;
  if(header===undefined || header===null || header==="")return new Map();
  requireValue(typeof header==="string" && header.length<=4096);
  const links=new Map();
  for(const part of header.split(",")){
    const match=/^\s*<([^<>]+)>; rel="(first|prev|next|last)"\s*$/.exec(part);
    requireValue(match && !links.has(match[2]));
    const u=new URL(match[1]);
    requireValue(u.protocol==="https:" && u.host==="api.github.com" && !u.username && !u.password && !u.hash &&
      ["/repos/"+REPO+suffix,"/repositories/"+repositoryId+suffix].includes(u.pathname));
    const params=[...u.searchParams.entries()];
    requireValue(params.length===Object.keys(filters).length+2 && new Set(params.map(x=>x[0])).size===params.length &&
      u.searchParams.get("per_page")===String(PAGE_SIZE) && Object.entries(filters).every(([k,v])=>u.searchParams.get(k)===v));
    const raw=u.searchParams.get("page");
    requireValue(typeof raw==="string" && /^[1-9][0-9]{0,2}$/.test(raw));
    const coord=Number(raw);requireValue(coord<=MAX_PAGES);
    links.set(match[2],coord);
  }
  requireValue((page===1&&!links.has("first")&&!links.has("prev")) ||
    (page>1&&links.get("first")===1&&links.get("prev")===page-1));
  return links;
}
async function nativePages(read,repositoryId,suffix,filters={}){
  const rows=[];let last=null;
  for(let page=1;page<=MAX_PAGES;page++){
    const reply=await read(page);
    requireValue(reply && Array.isArray(reply.data) && reply.data.length>0 && reply.data.length<=PAGE_SIZE);
    const links=pagination(reply,page,repositoryId,suffix,filters);
    if(page>1)requireValue(links.get("first")===1&&links.get("prev")===page-1);
    if(links.has("next")){
      requireValue(reply.data.length===PAGE_SIZE&&links.get("next")===page+1&&links.has("last")&&links.get("last")>=page+1);
      if(last===null)last=links.get("last");else requireValue(last===links.get("last"));
    }else{
      requireValue(!links.has("last")&&(last===null?page===1:last===page));
    }
    rows.push(...reply.data);
    if(!links.has("next"))return boundedNativeList(rows,MAX_PAGES*PAGE_SIZE);
  }
  throw new Error(REFUSAL);
}

async function selectDeploymentReceipt({github, context, requestedRun}) {
  try {
    requireValue(context?.repo?.owner+"/"+context?.repo?.repo===REPO &&
      context.ref==="refs/heads/main" && context.eventName==="workflow_dispatch" &&
      sha(context.sha) && positive(context.runId) &&
      typeof requestedRun==="string" && /^[1-9][0-9]{0,14}$/.test(requestedRun));
    const runId=Number(requestedRun);
    requireValue(positive(runId) && runId!==context.runId);
    const repo=context.repo;
    const {data:main}=await github.rest.repos.getBranch({...repo,branch:"main"});
    requireValue(protectedMain(main,context.sha));
    const {data:run}=await github.rest.actions.getWorkflowRun({...repo,run_id:runId});
    const attempt=nativeRun(run,runId,context.sha);
    const {data:attemptJobs}=await github.rest.actions.listJobsForWorkflowRunAttempt(
      {...repo,run_id:runId,attempt_number:attempt,per_page:100});
    const jobs=exactRows(attemptJobs,"jobs",64);
    requireValue(jobs.every(row=>row && positive(row.id)) && new Set(jobs.map(row=>row.id)).size===jobs.length);
    // The reviewed current immutable YAML has exactly one TEST-only named
    // receipt upload step. Avoid guessing a native default job display name.
    const matches=jobs.filter(job=>Array.isArray(job.steps) &&
      job.steps.some(step=>step?.name==="Upload exact successful TEST deployment receipt"));
    requireValue(matches.length===1);
    const job=matches[0];
    requireValue(job.run_id===runId && job.head_sha===context.sha &&
      (job.run_attempt===undefined || job.run_attempt===attempt) &&
      job.status==="completed" && job.conclusion==="success" &&
      Array.isArray(job.steps) && job.steps.length<=128 &&
      job.steps.every(step=>step && positive(step.number) && typeof step.name==="string"
        && typeof step.status==="string" && typeof step.conclusion==="string") &&
      new Set(job.steps.map(step=>step.number)).size===job.steps.length &&
      exactJobLink(runId,job.id).includes(job.html_url));
    requireValue(successStep(job.steps,"Publish") <
      successStep(job.steps,"Upload exact successful TEST deployment receipt"));

    const artifactName="identity-v2-deployment-"+runId+"-"+attempt+"-"+context.sha;
    const {data:list}=await github.rest.actions.listWorkflowRunArtifacts({...repo,run_id:runId,per_page:100});
    const records=exactRows(list,"artifacts",64);
    requireValue(records.every(row=>row && positive(row.id)) && new Set(records.map(row=>row.id)).size===records.length);
    const matchingArtifacts=records.filter(row=>row.name===artifactName);
    requireValue(matchingArtifacts.length===1);
    const {data:artifact}=await github.rest.actions.getArtifact({...repo,artifact_id:matchingArtifacts[0].id});
    requireValue(artifact?.id===matchingArtifacts[0].id && artifact.name===artifactName &&
      artifact.expired===false && positive(artifact.size_in_bytes) && artifact.size_in_bytes<=MAX_ZIP &&
      digest(artifact.digest) && artifact.digest===matchingArtifacts[0].digest &&
      artifact.size_in_bytes===matchingArtifacts[0].size_in_bytes &&
      artifact.workflow_run?.id===runId && artifact.workflow_run.head_sha===context.sha &&
      artifact.workflow_run.head_branch==="main" && artifact.workflow_run.repository_id===run.repository.id &&
      artifact.workflow_run.head_repository_id===run.repository.id);

    // Native current environment status must independently associate the
    // same exact job. A same-source status without run/job identity is not enough.
    const deploymentsRead=()=>nativePages(page=>github.rest.repos.listDeployments({...repo,environment:"test",per_page:PAGE_SIZE,page}),run.repository.id,"/deployments",{environment:"test"});
    const statusesRead=id=>nativePages(page=>github.rest.repos.listDeploymentStatuses({...repo,deployment_id:id,per_page:PAGE_SIZE,page}),run.repository.id,"/deployments/"+id+"/statuses");
    const deployments=await deploymentsRead();
    const statuses=await statusesRead(deployments[0].id);
    const {current,status}=nativeDeployment(deployments,statuses,context.sha,run,job);
    const {data:readback}=await github.rest.actions.getWorkflowRun({...repo,run_id:runId});
    const {data:mainAgain}=await github.rest.repos.getBranch({...repo,branch:"main"});
    requireValue(nativeRun(readback,runId,context.sha)===attempt &&
      readback.repository.id===run.repository.id && readback.run_started_at===run.run_started_at && readback.updated_at===run.updated_at
      && protectedMain(mainAgain,context.sha));
    const againDeployments=await deploymentsRead();
    const againStatuses=await statusesRead(current.id);
    requireValue(JSON.stringify(againDeployments)===JSON.stringify(deployments) && JSON.stringify(againStatuses)===JSON.stringify(statuses));
    nativeDeployment(againDeployments,againStatuses,context.sha,readback,job);
    // A multi-page final traversal takes time. Recheck the exact source/run
    // after completing it, not merely before starting the last traversal.
    const {data:finalRun}=await github.rest.actions.getWorkflowRun({...repo,run_id:runId});
    const {data:finalMain}=await github.rest.repos.getBranch({...repo,branch:"main"});
    requireValue(nativeRun(finalRun,runId,context.sha)===attempt &&
      finalRun.repository.id===run.repository.id && finalRun.run_started_at===run.run_started_at &&
      finalRun.updated_at===run.updated_at && protectedMain(finalMain,context.sha));
    return Object.freeze({schema:1,repository:REPO,source:context.sha,run:String(runId),attempt:String(attempt),
      job:String(job.id),deployment:String(current.id),deploymentStatus:String(status.id),
      artifact:String(artifact.id),size:artifact.size_in_bytes,digest:artifact.digest.slice(7)});
  } catch (_) {
    throw new Error(REFUSAL);
  }
}

module.exports={selectDeploymentReceipt,REFUSAL};

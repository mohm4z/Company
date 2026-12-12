// End-to-end test of the Workflow service on a running cluster, over real HTTP, Oracle and Kafka: a definition is
// imported and published, then cases go through a task, a job with a retry, a message, a timer, a suspension and a
// business failure, on however many pods the service runs. It runs inside the cluster, in the qa-k6 pod that the
// development cluster's own test tooling starts with the qa-admin test account (QA_USER and QA_PASSWORD come from the
// Secret qa-credentials, so nobody types a password):
//   kubectl -n company exec -i qa-k6 -- sh -c 'mkdir -p /tmp/qa && cat > /tmp/qa/workflow.js' < workflow.js
//   kubectl -n company exec qa-k6 -- k6 run --quiet --no-color /tmp/qa/workflow.js
// Sign-in goes through the edge and Web.Bff, as a browser does; Workflow is called at its own Service, so the test
// does not depend on the gateway route. The role "QA all permissions" is brought to the whole permission catalog
// first, as its own bootstrap does, because Workflow's permissions are new to it.
import http from 'k6/http';
import { sleep } from 'k6';
import encoding from 'k6/encoding';
import exec from 'k6/execution';

export const options = { vus: 1, iterations: 1 };

const EDGE = __ENV.BASE || 'http://edge.company.svc.cluster.local:8080';
const WORKFLOW = __ENV.WORKFLOW || 'http://workflow-api.company.svc.cluster.local';
// Must be one of the callbacks registered for web-bff; the test never follows it, it only reads code/state/iss.
const CALLBACK = __ENV.CALLBACK || 'http://localhost:8080/auth/callback';
const QA_ROLE = 'QA all permissions';
const KEY = 'qa.settlement';
const JOB_TYPE = 'qa.pay';
const GROUP = 'QA_CLERKS';
const JSON_HEADERS = { 'Content-Type': 'application/json', Accept: 'application/json, application/problem+json' };

const DOCUMENT = {
  schemaVersion: 1,
  key: KEY,
  owner: 'qa',
  name: { en: 'QA settlement', ar: 'تسوية الاختبار' },
  variables: { receipt: { type: 'object' }, note: { type: 'string' } },
  messages: [{ name: 'qa-confirmed', payload: { note: { type: 'string', required: true } } }],
  steps: [
    { code: 'START', kind: 'start', name: { en: 'Start', ar: 'البداية' } },
    { code: 'CHECK', kind: 'task', name: { en: 'Check', ar: 'تدقيق' },
      task: { title: { en: 'Check the invoice', ar: 'تدقيق الفاتورة' }, actors: { groups: [GROUP] }, sla: 'P1D' } },
    { code: 'PAY', kind: 'job', name: { en: 'Pay', ar: 'دفع' },
      job: { type: JOB_TYPE, resultInto: 'receipt', retries: 2, backoff: 'PT2S', timeout: 'PT10M' } },
    { code: 'CONFIRM', kind: 'wait', name: { en: 'Confirm', ar: 'تأكيد' } },
    { code: 'PAID', kind: 'end', name: { en: 'Paid', ar: 'مدفوع' }, outcome: 'PAID' },
    { code: 'REFUSED', kind: 'end', name: { en: 'Refused', ar: 'مرفوض' }, outcome: 'REFUSED' },
    { code: 'EXPIRED', kind: 'end', name: { en: 'Expired', ar: 'منتهي' }, outcome: 'EXPIRED' },
  ],
  transitions: [
    { code: 'BEGIN', from: 'START', to: 'CHECK', trigger: 'automatic', order: 1 },
    { code: 'OK', from: 'CHECK', to: 'PAY', trigger: 'manual', order: 1, name: { en: 'Pay it', ar: 'ادفع' } },
    { code: 'DONE', from: 'PAY', to: 'CONFIRM', trigger: 'jobCompleted', order: 1 },
    { code: 'NO_FUNDS', from: 'PAY', to: 'REFUSED', trigger: 'jobFailed', order: 2, errorCode: 'NO_FUNDS' },
    { code: 'CONFIRMED', from: 'CONFIRM', to: 'PAID', trigger: 'message', order: 1, message: 'qa-confirmed',
      effects: [{ do: 'setVariables', set: { note: { $: 'message.note' } } }] },
    { code: 'LATE', from: 'CONFIRM', to: 'EXPIRED', trigger: 'timer', order: 2, wait: 'PT6S' },
  ],
};

// A second process, for what an administrator sets and for a move between versions: its task comes from a push queue,
// its deadline from a setting counted on a working calendar, and its one task step changes its code between versions.
const INTAKE = 'qa.intake';
const intake = (step, run) => ({
  schemaVersion: 1,
  key: INTAKE,
  owner: 'qa',
  name: { en: `QA intake ${run}`, ar: 'استلام الاختبار' },
  calendar: 'qaweek',
  queues: [{ code: 'DESK', name: { en: 'Desk', ar: 'مكتب' }, audience: { groups: [GROUP] }, distribution: 'roundRobin', capacityPerPerson: 500 }],
  steps: [
    { code: 'START', kind: 'start', name: { en: 'Start', ar: 'البداية' } },
    { code: step, kind: 'task', name: { en: 'Look', ar: 'نظر' },
      task: { title: { en: `Look at the delivery (${step})`, ar: 'النظر في التسليم' }, queue: 'DESK', sla: { setting: 'intake.sla' }, businessTime: true } },
    { code: 'DONE', kind: 'end', name: { en: 'Done', ar: 'تم' }, outcome: 'DONE' },
  ],
  transitions: [
    { code: 'BEGIN', from: 'START', to: step, trigger: 'automatic', order: 1 },
    { code: 'FINISH', from: step, to: 'DONE', trigger: 'manual', order: 1, name: { en: 'Finish', ar: 'إنهاء' } },
  ],
});

let token = null;
let passed = 0;

function stop(message) {
  console.log(`FAILED  ${message}`);
  exec.test.abort(message);
}

function ok(condition, name, detail) {
  if (!condition) stop(`${name}${detail ? ': ' + detail : ''}`);
  passed += 1;
  console.log(`ok      ${name}`);
}

function uuid() {
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (c) => {
    const r = Math.floor(Math.random() * 16);
    return (c === 'x' ? r : (r & 0x3) | 0x8).toString(16);
  });
}

function param(url, name) {
  const match = url.match(new RegExp('[?&]' + name + '=([^&]*)'));
  return match ? decodeURIComponent(match[1]) : null;
}

function brief(response) {
  return `${response.status} ${String(response.body || '').slice(0, 300)}`;
}

/** The code flow with PKCE through Web.Bff; returns the access token. */
function signIn(user, password) {
  const jar = new http.CookieJar();
  const p = (extra) => Object.assign({ jar, redirects: 0 }, extra || {});
  let r = http.get(`${EDGE}/bff/auth/login?returnUrl=${encodeURIComponent(CALLBACK)}`, p());
  if (r.status !== 302) stop(`bff login ${r.status}`);
  r = http.get(r.headers.Location.startsWith('http') ? r.headers.Location : EDGE + r.headers.Location, p());
  if (r.status !== 302) stop(`authorize ${r.status}`);
  const returnUrl = param(r.headers.Location, 'returnUrl');
  r = http.post(`${EDGE}/identity/account/login`, JSON.stringify({ userName: user, password, returnUrl }), p({ headers: JSON_HEADERS }));
  if (r.status !== 200 || r.json().status !== 'Succeeded') stop(`sign-in as ${user} answered ${r.status}`);
  const next = r.json().returnUrl;
  r = http.get(next.startsWith('http') ? next : EDGE + next, p());
  if (r.status !== 302) stop(`authorize after sign-in ${r.status}`);
  const callback = r.headers.Location;
  r = http.post(`${EDGE}/bff/auth/token`, JSON.stringify({
    code: param(callback, 'code'), state: param(callback, 'state'), iss: param(callback, 'iss'),
  }), p({ headers: JSON_HEADERS }));
  if (r.status !== 200) stop(`token ${r.status}`);
  return r.json().accessToken;
}

function call(base, method, path, body, idempotencyKey) {
  const headers = Object.assign({}, JSON_HEADERS, { Authorization: `Bearer ${token}` });
  if (idempotencyKey) headers['Idempotency-Key'] = idempotencyKey;
  return http.request(method, base + path, body === undefined ? null : JSON.stringify(body), { headers, redirects: 0 });
}

const edge = (method, path, body) => call(EDGE, method, path, body);
const wf = (method, path, body, key) => call(WORKFLOW, method, path, body, key);

function waitFor(probe, seconds, every) {
  const started = Date.now();
  while ((Date.now() - started) / 1000 < seconds) {
    const found = probe();
    if (found) return found;
    sleep(every || 0.5);
  }
  return null;
}

function theCase(id) {
  const r = wf('GET', `/v1/cases/${id}`);
  if (r.status !== 200) stop(`reading case ${id}: ${brief(r)}`);
  return r.json();
}

function start(businessKey, name) {
  const r = wf('POST', '/v1/cases', { definitionKey: KEY, businessKey, variables: {} }, uuid());
  ok(r.status === 201 && r.json().created && r.json().case.step === 'CHECK' && r.json().case.tasks.length === 1, name, brief(r));
  return r.json().case;
}

/** Claims the task of the case and takes the manual transition: the case is at its job step afterwards. */
function check(started, name) {
  const task = started.tasks[0].id;
  let r = wf('POST', `/v1/tasks/${task}/claim`, { version: started.tasks[0].version }, uuid());
  if (r.status !== 200) stop(`${name}: claim ${brief(r)}`);
  r = wf('POST', `/v1/tasks/${task}/complete`, { transition: 'OK', comment: 'checked by the test', version: r.json().version }, uuid());
  ok(r.status === 200 && theCase(started.id).step === 'PAY', name, brief(r));
}

/** Imports a document and publishes it; answers the number of the version. */
function publish(document, name) {
  let r = wf('POST', '/v1/definitions', { document }, uuid());
  if (r.status !== 200) stop(`${name}: import ${brief(r)}`);
  const errors = r.json().findings.filter((f) => f.severity === 'Error');
  if (errors.length) stop(`${name}: ${JSON.stringify(errors).slice(0, 600)}`);
  const definition = r.json().definition;
  if (definition.status === 'Published') return definition.version;
  r = wf('POST', `/v1/definitions/${definition.id}/publish`, { version: definition.rowVersion }, uuid());
  if (r.status !== 200) stop(`${name}: publish ${brief(r)}`);
  return definition.version;
}

/** A worker takes the job of this case, at this attempt, with a lease. */
function takeJob(caseId, attempt, seconds) {
  return waitFor(() => {
    const r = wf('POST', '/v1/jobs/activate', { types: [JOB_TYPE], max: 50, leaseSeconds: 30, worker: 'k6' });
    if (r.status !== 200) stop(`activate ${brief(r)}`);
    return r.json().jobs.find((job) => job.caseId === caseId && job.attempt === attempt);
  }, seconds || 20, 1);
}

export default function () {
  // ---- sign-in and permissions
  token = signIn(__ENV.QA_USER, __ENV.QA_PASSWORD);
  const me = JSON.parse(encoding.b64decode(token.split('.')[1], 'rawurl', 's')).sub;
  ok(Boolean(token) && Boolean(me), 'sign-in through the edge, Web.Bff and Identity');

  let r = edge('GET', '/api/authz/catalog');
  if (r.status !== 200) stop(`permission catalog ${brief(r)}`);
  const codes = r.json().flatMap((service) => service.permissions).filter((p) => !p.isDeprecated).map((p) => p.code).sort();
  const workflowCodes = codes.filter((code) => code.startsWith('Workflow.'));
  ok(workflowCodes.length >= 15, `AuthZ learned Workflow's permission manifest over Kafka (${workflowCodes.length} permissions)`);

  const roles = edge('GET', '/api/authz/roles?pageSize=200').json();
  const role = (roles.items || roles).find((x) => x.name === QA_ROLE);
  if (!role) stop(`role "${QA_ROLE}" is missing: run bootstrap_qa_admin.py once`);
  if (!(role.permissions.length === codes.length && codes.every((code) => role.permissions.includes(code)))) {
    r = edge('PUT', `/api/authz/roles/${role.id}`, { name: QA_ROLE, description: role.description, permissions: codes, version: role.version });
    if (r.status >= 300) stop(`updating role ${QA_ROLE}: ${brief(r)}`);
    console.log(`        role "${QA_ROLE}" brought to ${codes.length} permissions`);
  }
  const learned = waitFor(() => wf('GET', '/v1/definitions').status === 200, 120);
  ok(learned, "Workflow's permission cache has the caller's permissions (AuthZ -> Kafka -> Workflow)");
  ok(http.get(`${WORKFLOW}/v1/definitions`).status === 401, 'a call without a token is refused with 401');

  // ---- the caller as a person of the directory, and what earlier runs left open
  r = wf('PUT', `/v1/directory/qa/people/${me}`, { displayName: 'QA admin', groups: [{ code: GROUP }] });
  ok(r.status === 200, 'directory: the caller is a person with a group', brief(r));
  for (const open of wf('GET', '/v1/cases?take=200').json().filter((c) => (c.definitionKey === KEY || c.definitionKey === INTAKE) && c.closedAtUtc === null)) {
    wf('POST', `/v1/cases/${open.id}/cancel`, { reason: 'left by an earlier test run', version: theCase(open.id).version }, uuid());
  }

  // ---- definition
  const importKey = uuid();
  r = wf('POST', '/v1/definitions', { document: DOCUMENT }, importKey);
  if (r.status !== 200) stop(`import ${brief(r)}`);
  const errors = r.json().findings.filter((f) => f.severity === 'Error');
  ok(errors.length === 0, 'definition imported as a draft, the validator finds no error', JSON.stringify(errors).slice(0, 600));
  const definition = r.json().definition;
  r = wf('POST', '/v1/definitions', { document: DOCUMENT }, importKey);
  ok(r.status === 200 && r.json().definition.id === definition.id && r.headers['Idempotent-Replayed'] === 'true',
    'the same Idempotency-Key answers the first response again', brief(r));
  if (definition.status === 'Published') {
    ok(true, `existing published definition reused (version ${definition.version})`);
  } else {
    r = wf('POST', `/v1/definitions/${definition.id}/publish`, { version: definition.rowVersion }, uuid());
    ok(r.status === 200 && r.json().status === 'Published', `definition published (version ${definition.version})`, brief(r));
  }

  const run = Date.now().toString(36);

  // ---- A: task, job with a retry, message
  const a = start(`${run}-A`, 'A: case started, its task is offered');
  r = wf('POST', '/v1/cases', { definitionKey: KEY, businessKey: `${run}-A`, variables: {} }, uuid());
  ok(r.status === 200 && r.json().created === false && r.json().case.id === a.id, 'A: the same business key answers the open case, no second case', brief(r));
  r = wf('GET', '/v1/tasks?view=available&take=200');
  ok(r.status === 200 && r.json().some((task) => task.caseId === a.id), 'A: the task is in the list the caller may claim', brief(r));
  check(a, 'A: task claimed and completed, the case is at its job');

  let job = takeJob(a.id, 1);
  ok(job && job.leaseToken, 'A: a worker takes the job with a lease');
  r = wf('POST', `/v1/jobs/${job.id}/fail`, { errorCode: 'GATEWAY', message: 'first try', retry: true, attempt: 1, leaseToken: job.leaseToken }, uuid());
  ok(r.status === 200 && theCase(a.id).step === 'PAY', 'A: a failed attempt keeps the case at the job', brief(r));
  job = takeJob(a.id, 2, 60);
  ok(job, 'A: the second attempt is offered after the wait (timer round on Oracle)');
  r = wf('POST', `/v1/jobs/${job.id}/complete`, { result: { paid: true }, leaseToken: job.leaseToken }, uuid());
  let now = theCase(a.id);
  ok(r.status === 200 && now.step === 'CONFIRM' && now.variables.receipt && now.variables.receipt.paid === true,
    'A: job completed, its result is in the variables', `${brief(r)} step ${now.step}`);

  const messageId = uuid();
  r = wf('POST', '/v1/messages', { messageId, name: 'qa-confirmed', caseId: a.id, payload: { note: 'seen' } }, uuid());
  now = theCase(a.id);
  ok(r.status === 200 && now.status === 'Completed' && now.outcome === 'PAID' && now.variables.note === 'seen',
    'A: the message moved the case to its end', `${brief(r)} status ${now.status} outcome ${now.outcome}`);
  r = wf('POST', '/v1/messages', { messageId, name: 'qa-confirmed', caseId: a.id, payload: { note: 'seen' } }, uuid());
  ok(r.status === 200 && r.json().outcome === 'Duplicate', 'A: the same message id again is a duplicate', brief(r));
  r = wf('GET', `/v1/cases/${a.id}/history`);
  ok(r.status === 200 && r.json().items.length >= 6, `A: history has every move (${r.status === 200 ? r.json().items.length : 0} rows)`, brief(r));

  // ---- B: timer
  const b = start(`${run}-B`, 'B: case started');
  check(b, 'B: task done');
  job = takeJob(b.id, 1);
  r = wf('POST', `/v1/jobs/${job.id}/complete`, { result: { paid: true }, leaseToken: job.leaseToken }, uuid());
  ok(r.status === 200 && theCase(b.id).step === 'CONFIRM', 'B: job done, the case waits', brief(r));
  const expired = waitFor(() => { const c = theCase(b.id); return c.status === 'Completed' ? c : null; }, 90, 1);
  ok(expired && expired.outcome === 'EXPIRED', 'B: the timer fired on its own and closed the case', expired ? expired.outcome : 'still waiting after 90 s');

  // ---- C: suspend, resume, cancel
  const c = start(`${run}-C`, 'C: case started');
  r = wf('POST', `/v1/cases/${c.id}/suspend`, { reason: 'test', version: c.version }, uuid());
  ok(r.status === 200 && theCase(c.id).status === 'Suspended', 'C: case suspended', brief(r));
  r = wf('POST', `/v1/tasks/${c.tasks[0].id}/claim`, { version: theCase(c.id).tasks[0].version }, uuid());
  ok(r.status >= 400 && r.status < 500, `C: work on a suspended case is refused (${r.status})`, brief(r));
  r = wf('POST', `/v1/cases/${c.id}/resume`, { reason: 'test', version: theCase(c.id).version }, uuid());
  ok(r.status === 200 && theCase(c.id).status === 'Running', 'C: case resumed', brief(r));
  r = wf('POST', `/v1/tasks/${c.tasks[0].id}/claim`, { version: theCase(c.id).tasks[0].version }, uuid());
  ok(r.status === 200, 'C: the task is claimed after the resume', brief(r));
  r = wf('POST', `/v1/cases/${c.id}/cancel`, { reason: 'test', version: theCase(c.id).version }, uuid());
  ok(r.status === 200 && theCase(c.id).status === 'Cancelled', 'C: case cancelled', brief(r));

  // ---- D: a business failure of the job
  const d = start(`${run}-D`, 'D: case started');
  check(d, 'D: task done');
  job = takeJob(d.id, 1);
  r = wf('POST', `/v1/jobs/${job.id}/fail`, { errorCode: 'NO_FUNDS', message: 'no funds', leaseToken: job.leaseToken }, uuid());
  now = theCase(d.id);
  ok(r.status === 200 && now.status === 'Completed' && now.outcome === 'REFUSED', 'D: the error code took its own transition', `${brief(r)} outcome ${now.outcome}`);

  // ---- E: a setting, a working calendar, a push queue, and a running case that follows its definition to a new version
  const days = {};
  for (const day of ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday']) days[day] = ['08:00-16:00'];
  r = wf('PUT', '/v1/calendars/qa/qaweek', { timeZone: 'Asia/Riyadh', week: days, days: {} });
  ok(r.status === 200, 'E: a working calendar is written', brief(r));
  r = wf('PUT', '/v1/settings/qa/intake.sla', { value: 'PT4H' });
  ok(r.status === 200, 'E: a setting is written', brief(r));
  r = wf('GET', '/v1/settings?owner=qa');
  ok(r.status === 200 && r.json().some((setting) => setting.key === 'intake.sla' && setting.value === 'PT4H'), 'E: the setting is listed with its value', brief(r));

  const from = publish(intake('REVIEW', run), 'E: first version');
  r = wf('POST', '/v1/cases', { definitionKey: INTAKE, businessKey: `${run}-E`, variables: {} }, uuid());
  if (r.status !== 201) stop(`E: start ${brief(r)}`);
  const e = r.json().case;
  ok(e.step === 'REVIEW' && e.tasks.length === 1 && e.tasks[0].assignee === me && e.tasks[0].status === 'Reserved',
    'E: the push queue gave the task to a person at once (round robin)', JSON.stringify(e.tasks).slice(0, 400));
  const dueInHours = (new Date(e.tasks[0].dueAtUtc).getTime() - Date.now()) / 3600000;
  ok(Boolean(e.tasks[0].dueAtUtc) && dueInHours >= 3.9 && dueInHours <= 24 * 4,
    `E: the deadline is four working hours ahead on the calendar (due ${e.tasks[0].dueAtUtc})`, String(dueInHours));
  r = wf('GET', '/v1/queues');
  ok(r.status === 200 && r.json().some((queue) => queue.definitionKey === INTAKE && queue.code === 'DESK' && queue.distribution === 'RoundRobin' && queue.held >= 1),
    'E: the queue is listed with what is held', brief(r));
  r = wf('GET', `/v1/tasks/administer?definitionKey=${INTAKE}&queue=DESK&take=20`);
  ok(r.status === 200 && r.json().some((task) => task.caseId === e.id), 'E: an administrator sees the open tasks of the queue', brief(r));

  const to = publish(intake('CHECK', run), 'E: second version');
  ok(to === from + 1, `E: a second version is published (${from} then ${to})`);
  r = wf('POST', '/v1/migrations', { definitionKey: INTAKE, fromVersion: from, toVersion: to }, uuid());
  ok(r.status === 200 && r.json().checked === 1 && r.json().movable === 0 && r.json().refusals[0].reason.indexOf('REVIEW') >= 0,
    'E: a plan without a step map is checked and says why the case cannot move', brief(r));
  r = wf('POST', '/v1/migrations', { definitionKey: INTAKE, fromVersion: from, toVersion: to, stepMap: { REVIEW: 'CHECK' } }, uuid());
  ok(r.status === 200 && r.json().status === 'Planned' && r.json().checked === 1 && r.json().movable === 1, 'E: with the step map the plan says the case can move', brief(r));
  const plan = r.json().id;
  r = wf('POST', `/v1/migrations/${plan}/execute`, undefined, uuid());
  ok(r.status === 200 && r.json().status === 'Running', 'E: the plan is handed to the migration round', brief(r));
  const moved = waitFor(() => {
    wf('POST', '/v1/operations/rounds/migrations/run', undefined, uuid());
    const seen = theCase(e.id);
    return seen.definitionVersion === to && seen.step === 'CHECK' ? seen : null;
  }, 120, 2);
  ok(moved && moved.tasks.length === 1 && moved.tasks[0].id === e.tasks[0].id && moved.tasks[0].assignee === me && moved.tasks[0].step === 'CHECK',
    'E: the running case is on the new version, in its step under the new code, and its task kept its holder', JSON.stringify(moved).slice(0, 400));
  r = wf('GET', `/v1/cases/${e.id}/history`);
  ok(r.status === 200 && r.json().items.some((line) => line.kind === 'VersionChanged'), 'E: the history of the case says so', brief(r));
  const finished = waitFor(() => {
    wf('POST', '/v1/operations/rounds/migrations/run', undefined, uuid());
    const seen = wf('GET', `/v1/migrations/${plan}`);
    return seen.status === 200 && seen.json().status === 'Completed' ? seen.json() : null;
  }, 120, 2);
  ok(finished && finished.moved === 1 && finished.refused === 0, 'E: the plan is completed: one case tree moved, none refused', JSON.stringify(finished).slice(0, 300));
  r = wf('POST', `/v1/tasks/${e.tasks[0].id}/complete`, { transition: 'FINISH', version: moved.tasks[0].version }, uuid());
  now = theCase(e.id);
  ok(r.status === 200 && now.status === 'Completed' && now.outcome === 'DONE', 'E: the case finishes by the rules of the new version', `${brief(r)} status ${now.status}`);

  // ---- operations
  r = wf('GET', '/v1/operations/status');
  ok(r.status === 200 && r.json().timerLagSeconds >= 0 && r.json().outboxLagSeconds >= 0 &&
    r.json().jobBacklog >= 0 && r.json().openIncidents >= 0, 'operations: lag and backlog are reported', brief(r));
  r = wf('GET', '/v1/operations/rounds');
  ok(r.status === 200 && ['timers', 'messages', 'distribution', 'absence', 'migrations', 'retention'].every((name) => r.json().some((round) => round.name === name)),
    'operations: the six background rounds are listed', brief(r));
  for (const name of ['distribution', 'absence', 'retention']) {
    const ran = wf('POST', `/v1/operations/rounds/${name}/run`, undefined, uuid());
    ok(ran.status === 200 && ran.json().name === name, `operations: the ${name} round runs on request`, brief(ran));
  }
  r = wf('POST', '/v1/operations/rounds/timers/run', undefined, uuid());
  ok(r.status === 200 && r.json().name === 'timers', 'operations: a round runs on request (the door for a scheduler outside)', brief(r));
  r = wf('GET', '/v1/incidents');
  ok(r.status === 200 && Array.isArray(r.json()), `operations: incidents are listed (${r.status === 200 ? r.json().length : '?'} open)`, brief(r));

  // ---- through the gateway: the same service under /api/workflow, as a screen reaches it
  r = edge('GET', '/api/workflow/v1/definitions');
  const direct = wf('GET', '/v1/definitions');
  ok(r.status === 200 && direct.status === 200 && r.body === direct.body,
    'gateway: /api/workflow answers what the service answers', brief(r));
  r = edge('GET', `/api/workflow/v1/cases/${e.id}`);
  ok(r.status === 200 && r.json().id === e.id && r.json().status === 'Completed', 'gateway: a case is read through the gateway', brief(r));
  r = call(EDGE, 'POST', '/api/workflow/v1/operations/rounds/timers/run', undefined, uuid());
  ok(r.status === 200 && r.json().name === 'timers', 'gateway: a write with its idempotency key passes through', brief(r));
  r = http.get(`${EDGE}/api/workflow/v1/definitions`, { redirects: 0 });
  ok(r.status === 401, 'gateway: a call without a token is refused with 401', `answered ${r.status}`);

  console.log(`PASSED  ${passed} checks, run ${run}, cases ${a.id} ${b.id} ${c.id} ${d.id} ${e.id}`);
}

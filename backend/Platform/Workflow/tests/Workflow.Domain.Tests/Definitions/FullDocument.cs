namespace Workflow.Domain.Tests.Definitions;

/// <summary>
/// One document that writes every property of docs/plans/WORKFLOW-PLAN.md §§3.1–3.4 and every word of every word list,
/// assembled from the plan's blocks. It is not a valid process by §3.5 — the plan's own task block is not — and it
/// does not have to be: it is here to be read, written and hashed.
/// </summary>
internal static class FullDocument
{
    public const string UserId = "3f2b6c1e-0d4a-4b8e-9c57-1a2b3c4d5e6f";

    public const string Json = """
        {
          "schemaVersion": 1,
          "key": "buying.purchase-approval",
          "owner": "buying",
          "name": { "en": "Purchase approval", "ar": "اعتماد الشراء" },
          "caseTitle": { "en": "Purchase {vars.reference}", "ar": "شراء {vars.reference}" },
          "calendar": "default",
          "access": {
            "start": { "groups": ["REQUESTERS"] },
            "read": { "groups": ["AUDITORS"] },
            "administer": { "groups": ["BUYING_ADMINS"] },
            "clients": ["reporting"]
          },
          "variables": {
            "reference": { "type": "string", "required": true, "maxLength": 40 },
            "amount": { "type": "number", "required": true, "min": 0, "max": 5000000.5 },
            "managerId": { "type": "string" },
            "iban": { "type": "string", "sensitive": true },
            "category": { "type": "string", "enum": ["GOODS", "SERVICES"] },
            "urgent": { "type": "boolean" },
            "neededOn": { "type": "date" },
            "approvedAt": { "type": "datetime" },
            "committee": { "type": "array" },
            "level": { "type": "object" }
          },
          "queues": [
            { "code": "FINANCE", "name": { "en": "Finance", "ar": "المالية" },
              "audience": { "groups": ["FINANCE"] },
              "distribution": "shortestQueue", "capacityPerPerson": 15, "returnAfterAbsence": "PT30M" },
            { "code": "LEGAL", "name": { "en": "Legal", "ar": "الشؤون القانونية" },
              "audience": { "groups": ["LEGAL"] }, "distribution": "pull" },
            { "code": "DESK", "name": { "en": "Desk", "ar": "المكتب" },
              "audience": { "groups": ["hr:LINE_MANAGERS"] },
              "distribution": "roundRobin", "capacityPerPerson": 4, "returnAfterAbsence": { "setting": "desk.return-after" } }
          ],
          "reasonLists": {
            "REJECT_REASONS": [ { "code": "BUDGET", "name": { "en": "No budget", "ar": "لا توجد ميزانية" } } ]
          },
          "decisions": [
            { "code": "LEVEL", "hitPolicy": "first",
              "rules": [ { "when": { "field": "vars.amount", "op": "gt", "value": 100000 },
                           "then": { "route": "DIRECTOR", "sla": "P1D" } } ],
              "default": { "route": "MANAGER", "sla": "P2D" } },
            { "code": "RISK", "hitPolicy": "unique", "rules": [], "default": { "risk": 0 } }
          ],
          "messages": [
            { "name": "purchase-withdrawn",
              "payload": { "reason": { "type": "string", "maxLength": 200 } },
              "whenNotAwaited": "refuse" },
            { "name": "purchase-requested",
              "payload": { "reference": { "type": "string", "required": true }, "amount": { "type": "number" } },
              "whenNotAwaited": "keep", "keepFor": "P7D",
              "starts": { "variables": { "reference": { "$": "message.reference" }, "amount": { "$": "message.amount" } } } }
          ],
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "CLASSIFY", "kind": "route", "name": { "en": "Classify", "ar": "تصنيف" },
              "onEnter": [ { "do": "decide", "decision": "LEVEL", "into": "level" } ],
              "onExit": [ { "do": "increment", "variable": "amount", "by": 2.5 } ] },
            { "code": "MANAGER_REVIEW", "kind": "task", "name": { "en": "Manager review", "ar": "مراجعة المدير" },
              "task": {
                "title": { "en": "Approve purchase", "ar": "اعتماد الشراء" },
                "queue": "FINANCE",
                "actors": { "users": ["3f2b6c1e-0d4a-4b8e-9c57-1a2b3c4d5e6f", { "$": "vars.managerId" }],
                            "groups": ["FINANCE", "hr:LINE_MANAGERS"], "scoped": true,
                            "permission": "Workflow.Tasks.Administer",
                            "managerOf": "starter",
                            "starter": true },
                "assignment": "distribute",
                "retainFrom": "REVIEW",
                "holderOnly": true,
                "multi": { "mode": "parallel", "completion": { "APPROVE": { "count": 2 }, "REJECT": "any" } },
                "sla": "P2D",
                "slaFrom": "stepEntry",
                "businessTime": true,
                "escalation": [
                  { "after": "-PT4H", "action": "notify", "to": { "holder": true }, "template": "task-due-soon" },
                  { "after": "PT0S", "action": "notify", "to": { "managerOf": "holder" }, "template": "task-overdue" },
                  { "after": "P1D", "action": "reassign", "to": { "groups": ["SUPERVISORS"] } },
                  { "after": "P2D", "action": "move", "transition": "ESCALATE" } ],
                "fallback": { "groups": ["BUYING_ADMINS"] } } },
            { "code": "COMMITTEE", "kind": "task", "name": { "en": "Committee", "ar": "اللجنة" },
              "task": {
                "title": { "en": "Decide on {case.businessKey}", "ar": "قرار {case.businessKey}" },
                "actors": { "users": [ { "$": "vars.committee" } ],
                            "managerOf": { "of": { "$": "vars.managerId" }, "relation": "line", "source": "hr" } },
                "multi": { "mode": "sequential", "completion": { "APPROVE": "all" } },
                "sla": { "setting": "committee.sla" },
                "slaFrom": "caseStart" } },
            { "code": "OFFERED", "kind": "task", "name": { "en": "Offered", "ar": "معروضة" },
              "task": { "title": { "en": "Offered", "ar": "معروضة" }, "assignment": "offer", "sla": { "$": "vars.level.sla" } } },
            { "code": "DIRECT", "kind": "task", "name": { "en": "Direct", "ar": "مباشرة" },
              "task": { "title": { "en": "Direct", "ar": "مباشرة" }, "assignment": "direct" } },
            { "code": "BY_STARTER", "kind": "task", "name": { "en": "By the starter", "ar": "من البادئ" },
              "task": { "title": { "en": "By the starter", "ar": "من البادئ" }, "assignment": "starter" } },
            { "code": "RETAINED", "kind": "task", "name": { "en": "Retained", "ar": "محتفظ بها" },
              "task": { "title": { "en": "Retained", "ar": "محتفظ بها" }, "assignment": "retain" } },
            { "code": "HOLD", "kind": "wait", "name": { "en": "Hold", "ar": "انتظار" } },
            { "code": "RECORD", "kind": "job", "name": { "en": "Record approval", "ar": "تسجيل الاعتماد" },
              "job": { "type": "buying.record-approval", "input": { "reference": { "$": "vars.reference" } },
                       "resultInto": "record", "retries": 3, "backoff": "PT1M", "timeout": "PT15M" } },
            { "code": "REVIEWS", "kind": "fork", "name": { "en": "Reviews", "ar": "المراجعات" },
              "branches": [ { "code": "FINANCE", "start": "FIN_REVIEW", "outputs": ["finNote"] },
                            { "code": "LEGAL", "start": "LEGAL_REVIEW" } ],
              "join": "all", "endEarlyOn": ["REJECTED"] },
            { "code": "FIRST_OF", "kind": "fork", "name": { "en": "First of", "ar": "أول واحد" },
              "branches": [ { "code": "ONE", "start": "HOLD" } ], "join": "any" },
            { "code": "TWO_OF", "kind": "fork", "name": { "en": "Two of", "ar": "اثنان من" },
              "branches": [ { "code": "TWO", "start": "HOLD" } ], "join": { "count": 2 } },
            { "code": "DETACHED", "kind": "fork", "name": { "en": "Detached", "ar": "منفصل" },
              "branches": [ { "code": "THREE", "start": "HOLD" } ], "join": "none" },
            { "code": "VENDOR_CHECK", "kind": "call", "name": { "en": "Vendor check", "ar": "فحص المورد" },
              "call": { "definition": "buying.vendor-check", "version": "latest",
                        "input": { "vendorId": { "$": "vars.vendorId" } }, "outputs": ["score"] } },
            { "code": "PINNED_CHECK", "kind": "call", "name": { "en": "Pinned check", "ar": "فحص مثبت" },
              "call": { "definition": "buying.vendor-check", "version": 3 } },
            { "code": "APPROVED", "kind": "end", "outcome": "APPROVED", "name": { "en": "Approved", "ar": "معتمد" } }
          ],
          "transitions": [
            { "code": "APPROVE", "from": "FIN_REVIEW", "to": "FIN_OK", "trigger": "manual", "order": 1,
              "name": { "en": "Approve", "ar": "اعتماد" },
              "on": "task",
              "condition": { "all": [ { "field": "vars.amount", "op": "gt", "value": 1000 },
                                      { "any": [ { "field": "vars.category", "op": "in", "value": ["GOODS"] },
                                                 { "not": { "field": "actor.groups", "op": "contains", "value": "FINANCE" } } ] } ] },
              "rights": { "allow": { "permission": "Workflow.Tasks.Work" }, "notStarter": true, "notActorOf": ["MANAGER_REVIEW"] },
              "form": [
                { "key": "finNote", "label": { "en": "Note", "ar": "ملاحظة" }, "type": "textarea", "maxLength": 500 },
                { "key": "reference", "label": { "en": "Reference", "ar": "المرجع" }, "type": "text", "required": true },
                { "key": "amount", "label": { "en": "Amount", "ar": "المبلغ" }, "type": "number", "min": 0, "max": 100 },
                { "key": "urgent", "label": { "en": "Urgent", "ar": "عاجل" }, "type": "boolean" },
                { "key": "neededOn", "label": { "en": "Needed on", "ar": "مطلوب في" }, "type": "date" },
                { "key": "approvedAt", "label": { "en": "Approved at", "ar": "اعتمد في" }, "type": "datetime" },
                { "key": "category", "label": { "en": "Category", "ar": "الفئة" }, "type": "select",
                  "options": [ { "value": "GOODS", "label": { "en": "Goods", "ar": "بضائع" } },
                               { "value": "SERVICES", "label": { "en": "Services", "ar": "خدمات" } } ] },
                { "key": "committee", "label": { "en": "Committee", "ar": "اللجنة" }, "type": "multiselect",
                  "options": [ { "value": 1, "label": { "en": "One", "ar": "واحد" } } ] }
              ],
              "requiresComment": false, "requiresReason": false, "reasonList": "REJECT_REASONS",
              "effects": [
                { "do": "setVariables", "set": { "approvedAt": { "$now": true }, "urgent": false, "category": { "$": "vars.category" } } },
                { "do": "increment", "variable": "amount" },
                { "do": "decide", "decision": "LEVEL", "into": "level" },
                { "do": "setPriority", "value": 7 },
                { "do": "raiseSignal", "type": "purchase-approved",
                  "payload": { "reference": { "$": "vars.reference" }, "at": { "$now": true }, "tags": ["a", 1, true, null, { "k": "v" }] } },
                { "do": "notify", "to": { "managerOf": "holder", "holder": true }, "template": "purchase-approved" }
              ] },
            { "code": "WITHDRAW", "from": "MANAGER_REVIEW", "to": "APPROVED", "trigger": "manual", "order": 2,
              "name": { "en": "Withdraw", "ar": "سحب" }, "on": "case",
              "rights": { "allow": { "starter": true } }, "requiresComment": true, "requiresReason": true,
              "reasonList": "REJECT_REASONS" },
            { "code": "SORT", "from": "CLASSIFY", "to": "HOLD", "trigger": "automatic", "order": 1,
              "condition": { "all": [
                { "field": "vars.level.route", "op": "eq", "value": "DIRECTOR" },
                { "field": "case.priority", "op": "ne", "value": 5 },
                { "field": "vars.amount", "op": "gte", "valueOf": "settings.limit" },
                { "field": "vars.amount", "op": "lt", "value": 1e5 },
                { "field": "vars.amount", "op": "lte", "value": 100000.0 },
                { "field": "vars.category", "op": "nin", "value": ["GOODS", "SERVICES"] },
                { "field": "vars.reference", "op": "startsWith", "value": "PO-" },
                { "field": "vars.managerId", "op": "exists" },
                { "field": "vars.iban", "op": "empty" },
                { "field": "step.enteredAt", "op": "lt", "valueOf": "now" },
                { "field": "branches.FINANCE.outcome", "op": "eq", "value": "REJECTED" },
                { "field": "calls.VENDOR_CHECK.score", "op": "gt", "value": 0.5 },
                { "field": "message.reason", "op": "ne", "value": null },
                { "field": "job.errorCode", "op": "eq", "value": "DUPLICATE" }
              ] } },
            { "code": "GIVE_UP", "from": "HOLD", "to": "APPROVED", "trigger": "timer", "order": 1,
              "wait": "P10D", "businessTime": false },
            { "code": "BY_SETTING", "from": "HOLD", "to": "APPROVED", "trigger": "timer", "order": 2,
              "wait": { "setting": "hold.limit" }, "businessTime": true },
            { "code": "BY_FIELD", "from": "HOLD", "to": "APPROVED", "trigger": "timer", "order": 3,
              "wait": { "$": "vars.level.sla" } },
            { "code": "ESCALATE", "from": "MANAGER_REVIEW", "to": "COMMITTEE", "trigger": "timer", "order": 4 },
            { "code": "HOST_WITHDREW", "from": "HOLD", "to": "APPROVED", "trigger": "message", "order": 5,
              "message": "purchase-withdrawn" },
            { "code": "RECORDED", "from": "RECORD", "to": "APPROVED", "trigger": "jobCompleted", "order": 1 },
            { "code": "REFUSED", "from": "RECORD", "to": "APPROVED", "trigger": "jobFailed", "order": 2,
              "errorCode": "DUPLICATE" },
            { "code": "JOINED", "from": "REVIEWS", "to": "CLASSIFY", "trigger": "joined", "order": 1 },
            { "code": "STUCK", "from": "MANAGER_REVIEW", "to": "COMMITTEE", "trigger": "deadlock", "order": 9 }
          ],
          "layout": { "steps": { "START": { "x": 40, "y": 80.5 } }, "zoom": 1, "$designer": "v2", "notes": ["draft", null, true] }
        }
        """;
}

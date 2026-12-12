namespace Workflow.TestSupport;

/// <summary>Definition documents the tests of every layer share.</summary>
public static class SampleDocuments
{
    /// <summary>A purchase: big amounts go to a manager first, then finance approves, a client system records it.</summary>
    public const string Purchase = """
        {
          "schemaVersion": 1,
          "key": "buying.purchase",
          "owner": "buying",
          "name": { "en": "Purchase", "ar": "شراء" },
          "variables": {
            "amount": { "type": "number", "required": true, "min": 0 },
            "note": { "type": "string", "maxLength": 20 },
            "rounds": { "type": "number" },
            "secret": { "type": "string", "sensitive": true },
            "record": { "type": "object" }
          },
          "reasonLists": { "REJECT": [ { "code": "BUDGET", "name": { "en": "Budget", "ar": "الميزانية" } } ] },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "ROUTE", "kind": "route", "name": { "en": "Route", "ar": "توجيه" } },
            { "code": "MANAGER", "kind": "task", "name": { "en": "Manager", "ar": "المدير" },
              "task": { "title": { "en": "Approve {vars.amount}", "ar": "اعتماد {vars.amount}" }, "actors": { "groups": ["MANAGERS"] }, "sla": "P2D" } },
            { "code": "FINANCE", "kind": "task", "name": { "en": "Finance", "ar": "المالية" },
              "task": { "title": { "en": "Pay", "ar": "صرف" }, "actors": { "groups": ["FINANCE"] }, "holderOnly": true } },
            { "code": "RECORD", "kind": "job", "name": { "en": "Record", "ar": "تسجيل" },
              "job": { "type": "buying.record-approval", "input": { "amount": { "$": "vars.amount" } }, "resultInto": "record" } },
            { "code": "APPROVED", "kind": "end", "name": { "en": "Approved", "ar": "معتمد" }, "outcome": "APPROVED" },
            { "code": "REJECTED", "kind": "end", "name": { "en": "Rejected", "ar": "مرفوض" }, "outcome": "REJECTED" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "ROUTE", "trigger": "automatic", "order": 1 },
            { "code": "BIG", "from": "ROUTE", "to": "MANAGER", "trigger": "automatic", "order": 1,
              "condition": { "field": "vars.amount", "op": "gt", "value": 1000 } },
            { "code": "SMALL", "from": "ROUTE", "to": "FINANCE", "trigger": "automatic", "order": 2 },
            { "code": "APPROVE", "from": "MANAGER", "to": "FINANCE", "trigger": "manual", "order": 1,
              "name": { "en": "Approve", "ar": "اعتماد" }, "rights": { "notStarter": true },
              "form": [ { "key": "note", "label": { "en": "Note", "ar": "ملاحظة" }, "type": "text" },
                        { "key": "secret", "label": { "en": "Secret", "ar": "سري" }, "type": "text" } ],
              "effects": [ { "do": "increment", "variable": "rounds" } ] },
            { "code": "REJECT", "from": "MANAGER", "to": "REJECTED", "trigger": "manual", "order": 2,
              "name": { "en": "Reject", "ar": "رفض" }, "requiresComment": true, "requiresReason": true, "reasonList": "REJECT" },
            { "code": "APPROVE", "from": "FINANCE", "to": "RECORD", "trigger": "manual", "order": 1,
              "name": { "en": "Approve", "ar": "اعتماد" }, "rights": { "notActorOf": ["MANAGER"] } },
            { "code": "RECORDED", "from": "RECORD", "to": "APPROVED", "trigger": "jobCompleted", "order": 1 },
            { "code": "FAILED", "from": "RECORD", "to": "REJECTED", "trigger": "jobFailed", "order": 2 }
          ]
        }
        """;

    /// <summary>
    /// A delivery: a packer packs, then the case waits for the carrier's message; three days without it and the
    /// parcel is lost. A message can open the case, one is kept when it comes early, one is refused.
    /// </summary>
    public const string Delivery = """
        {
          "schemaVersion": 1,
          "key": "shipping.delivery",
          "owner": "shipping",
          "name": { "en": "Delivery", "ar": "توصيل" },
          "variables": {
            "address": { "type": "string", "required": true },
            "tracking": { "type": "string" }
          },
          "messages": [
            { "name": "order-placed", "payload": { "address": { "type": "string", "required": true } },
              "starts": { "variables": { "address": { "$": "message.address" } } } },
            { "name": "parcel-collected", "payload": { "tracking": { "type": "string", "required": true } },
              "whenNotAwaited": "keep", "keepFor": "P1D" },
            { "name": "order-cancelled" }
          ],
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "PACK", "kind": "task", "name": { "en": "Pack", "ar": "تجهيز" },
              "task": { "title": { "en": "Pack the parcel", "ar": "تجهيز الطرد" }, "actors": { "groups": ["PACKERS"] }, "sla": "PT4H" } },
            { "code": "TRANSIT", "kind": "wait", "name": { "en": "In transit", "ar": "في الطريق" } },
            { "code": "DELIVERED", "kind": "end", "name": { "en": "Delivered", "ar": "تم التوصيل" }, "outcome": "DELIVERED" },
            { "code": "LOST", "kind": "end", "name": { "en": "Lost", "ar": "مفقود" }, "outcome": "LOST" },
            { "code": "CANCELLED", "kind": "end", "name": { "en": "Cancelled", "ar": "ملغي" }, "outcome": "CANCELLED" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "PACK", "trigger": "automatic", "order": 1 },
            { "code": "PACKED", "from": "PACK", "to": "TRANSIT", "trigger": "manual", "order": 1, "name": { "en": "Packed", "ar": "تم التجهيز" } },
            { "code": "COLLECTED", "from": "TRANSIT", "to": "DELIVERED", "trigger": "message", "order": 1, "message": "parcel-collected",
              "effects": [ { "do": "setVariables", "set": { "tracking": { "$": "message.tracking" } } } ] },
            { "code": "CANCEL", "from": "TRANSIT", "to": "CANCELLED", "trigger": "message", "order": 2, "message": "order-cancelled" },
            { "code": "TIMEOUT", "from": "TRANSIT", "to": "LOST", "trigger": "timer", "order": 3, "wait": "P3D" }
          ]
        }
        """;

    /// <summary>
    /// A review: finance and legal look at a purchase at the same time; one rejection ends both. An approved one
    /// goes to the vendor check, a case of its own on <see cref="VendorCheck"/>.
    /// </summary>
    public const string Review = """
        {
          "schemaVersion": 1,
          "key": "buying.review",
          "owner": "buying",
          "name": { "en": "Review", "ar": "مراجعة" },
          "variables": {
            "vendor": { "type": "string", "required": true },
            "finNote": { "type": "string" }
          },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "REVIEWS", "kind": "fork", "name": { "en": "Reviews", "ar": "المراجعات" },
              "branches": [ { "code": "FINANCE", "start": "FIN_REVIEW", "outputs": ["finNote"] },
                            { "code": "LEGAL", "start": "LEGAL_REVIEW" } ],
              "join": "all", "endEarlyOn": ["REJECTED"] },
            { "code": "FIN_REVIEW", "kind": "task", "name": { "en": "Finance review", "ar": "مراجعة المالية" },
              "task": { "title": { "en": "Finance review", "ar": "مراجعة المالية" }, "actors": { "groups": ["FINANCE"] } } },
            { "code": "FIN_OK", "kind": "end", "name": { "en": "Finance agreed", "ar": "وافقت المالية" }, "outcome": "APPROVED" },
            { "code": "FIN_NO", "kind": "end", "name": { "en": "Finance refused", "ar": "رفضت المالية" }, "outcome": "REJECTED" },
            { "code": "LEGAL_REVIEW", "kind": "task", "name": { "en": "Legal review", "ar": "مراجعة قانونية" },
              "task": { "title": { "en": "Legal review", "ar": "مراجعة قانونية" }, "actors": { "groups": ["LEGAL"] } } },
            { "code": "LEGAL_OK", "kind": "end", "name": { "en": "Legal agreed", "ar": "وافق القانوني" }, "outcome": "APPROVED" },
            { "code": "LEGAL_NO", "kind": "end", "name": { "en": "Legal refused", "ar": "رفض القانوني" }, "outcome": "REJECTED" },
            { "code": "DECIDE", "kind": "route", "name": { "en": "Decide", "ar": "قرار" } },
            { "code": "VENDOR", "kind": "call", "name": { "en": "Vendor check", "ar": "فحص المورد" },
              "call": { "definition": "buying.vendor-check", "input": { "vendor": { "$": "vars.vendor" } }, "outputs": ["score"] } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "APPROVED" },
            { "code": "REFUSED", "kind": "end", "name": { "en": "Refused", "ar": "مرفوض" }, "outcome": "REJECTED" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "REVIEWS", "trigger": "automatic", "order": 1 },
            { "code": "JOINED", "from": "REVIEWS", "to": "DECIDE", "trigger": "joined", "order": 1 },
            { "code": "STALLED", "from": "REVIEWS", "to": "REFUSED", "trigger": "timer", "order": 2, "wait": "P14D" },
            { "code": "FIN_APPROVE", "from": "FIN_REVIEW", "to": "FIN_OK", "trigger": "manual", "order": 1, "name": { "en": "Approve", "ar": "اعتماد" },
              "form": [ { "key": "finNote", "label": { "en": "Note", "ar": "ملاحظة" }, "type": "text" } ] },
            { "code": "FIN_REJECT", "from": "FIN_REVIEW", "to": "FIN_NO", "trigger": "manual", "order": 2, "name": { "en": "Reject", "ar": "رفض" } },
            { "code": "LEGAL_APPROVE", "from": "LEGAL_REVIEW", "to": "LEGAL_OK", "trigger": "manual", "order": 1, "name": { "en": "Approve", "ar": "اعتماد" } },
            { "code": "LEGAL_REJECT", "from": "LEGAL_REVIEW", "to": "LEGAL_NO", "trigger": "manual", "order": 2, "name": { "en": "Reject", "ar": "رفض" } },
            { "code": "FIN_SAID_NO", "from": "DECIDE", "to": "REFUSED", "trigger": "automatic", "order": 1,
              "condition": { "field": "branches.FINANCE.outcome", "op": "eq", "value": "REJECTED" } },
            { "code": "LEGAL_SAID_NO", "from": "DECIDE", "to": "REFUSED", "trigger": "automatic", "order": 2,
              "condition": { "field": "branches.LEGAL.outcome", "op": "eq", "value": "REJECTED" } },
            { "code": "AGREED", "from": "DECIDE", "to": "VENDOR", "trigger": "automatic", "order": 3 },
            { "code": "CHECKED", "from": "VENDOR", "to": "DONE", "trigger": "joined", "order": 1 }
          ]
        }
        """;

    /// <summary>
    /// A committee of three votes on a purchase: it is approved when all agree and rejected when two refuse. One
    /// approval beside one refusal can do neither, so the step has a way out for a split vote.
    /// </summary>
    public const string Committee = """
        {
          "schemaVersion": 1,
          "key": "buying.committee",
          "owner": "buying",
          "name": { "en": "Committee", "ar": "لجنة" },
          "variables": { "note": { "type": "string" } },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "VOTE", "kind": "task", "name": { "en": "Vote", "ar": "تصويت" },
              "task": { "title": { "en": "Vote on the purchase", "ar": "التصويت على الشراء" },
                        "actors": { "users": ["a1111111-1111-1111-1111-111111111111", "a2222222-2222-2222-2222-222222222222", "a3333333-3333-3333-3333-333333333333"] },
                        "multi": { "mode": "parallel", "completion": { "APPROVE": "all", "REJECT": { "count": 2 } } } } },
            { "code": "APPROVED", "kind": "end", "name": { "en": "Approved", "ar": "معتمد" }, "outcome": "APPROVED" },
            { "code": "REJECTED", "kind": "end", "name": { "en": "Rejected", "ar": "مرفوض" }, "outcome": "REJECTED" },
            { "code": "SPLIT", "kind": "end", "name": { "en": "Split", "ar": "منقسم" }, "outcome": "SPLIT" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "VOTE", "trigger": "automatic", "order": 1 },
            { "code": "APPROVE", "from": "VOTE", "to": "APPROVED", "trigger": "manual", "order": 1, "name": { "en": "Approve", "ar": "اعتماد" },
              "form": [ { "key": "note", "label": { "en": "Note", "ar": "ملاحظة" }, "type": "text" } ] },
            { "code": "REJECT", "from": "VOTE", "to": "REJECTED", "trigger": "manual", "order": 2, "name": { "en": "Reject", "ar": "رفض" } },
            { "code": "NO_MAJORITY", "from": "VOTE", "to": "SPLIT", "trigger": "deadlock", "order": 3 }
          ]
        }
        """;

    /// <summary>
    /// A sign-off with a deadline of one day and a chain behind it: a reminder to the holder, a notice to the
    /// holder's manager, the task given to the supervisors, and at last the case moved to the director.
    /// </summary>
    public const string SignOff = """
        {
          "schemaVersion": 1,
          "key": "buying.sign-off",
          "owner": "buying",
          "name": { "en": "Sign-off", "ar": "توقيع" },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "SIGN", "kind": "task", "name": { "en": "Sign", "ar": "توقيع" },
              "task": { "title": { "en": "Sign the order", "ar": "توقيع الطلب" }, "actors": { "groups": ["CLERKS"] }, "sla": "P1D",
                        "escalation": [
                          { "after": "-PT4H", "action": "notify", "to": { "holder": true }, "template": "task-due-soon" },
                          { "after": "PT0S", "action": "notify", "to": { "managerOf": "holder" }, "template": "task-overdue" },
                          { "after": "P1D", "action": "reassign", "to": { "groups": ["SUPERVISORS"] } },
                          { "after": "P2D", "action": "move", "transition": "ESCALATE" } ] } },
            { "code": "DIRECTOR", "kind": "task", "name": { "en": "Director", "ar": "المدير" },
              "task": { "title": { "en": "Sign as director", "ar": "توقيع المدير" }, "actors": { "groups": ["DIRECTORS"] } } },
            { "code": "SIGNED", "kind": "end", "name": { "en": "Signed", "ar": "موقع" }, "outcome": "SIGNED" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "SIGN", "trigger": "automatic", "order": 1 },
            { "code": "DONE", "from": "SIGN", "to": "SIGNED", "trigger": "manual", "order": 1, "name": { "en": "Sign", "ar": "توقيع" } },
            { "code": "ESCALATE", "from": "SIGN", "to": "DIRECTOR", "trigger": "timer", "order": 2 },
            { "code": "DIRECTOR_DONE", "from": "DIRECTOR", "to": "SIGNED", "trigger": "manual", "order": 1, "name": { "en": "Sign", "ar": "توقيع" } }
          ]
        }
        """;

    /// <summary>
    /// A settlement: a clerk checks the invoice, then a client system pays. A failed payment is tried again twice;
    /// only "no funds" has a way out of its own, so anything else that keeps failing needs a person.
    /// </summary>
    public const string Settlement = """
        {
          "schemaVersion": 1,
          "key": "buying.settlement",
          "owner": "buying",
          "name": { "en": "Settlement", "ar": "تسوية" },
          "variables": { "receipt": { "type": "object" } },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "CHECK", "kind": "task", "name": { "en": "Check", "ar": "تدقيق" },
              "task": { "title": { "en": "Check the invoice", "ar": "تدقيق الفاتورة" }, "actors": { "groups": ["CLERKS"] }, "sla": "P1D" } },
            { "code": "PAY", "kind": "job", "name": { "en": "Pay", "ar": "دفع" },
              "job": { "type": "buying.pay", "resultInto": "receipt", "retries": 2, "backoff": "PT1M", "timeout": "PT10M" } },
            { "code": "PAID", "kind": "end", "name": { "en": "Paid", "ar": "مدفوع" }, "outcome": "PAID" },
            { "code": "REFUSED", "kind": "end", "name": { "en": "Refused", "ar": "مرفوض" }, "outcome": "REFUSED" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "CHECK", "trigger": "automatic", "order": 1 },
            { "code": "OK", "from": "CHECK", "to": "PAY", "trigger": "manual", "order": 1, "name": { "en": "Pay it", "ar": "ادفع" } },
            { "code": "DONE", "from": "PAY", "to": "PAID", "trigger": "jobCompleted", "order": 1 },
            { "code": "NO_FUNDS", "from": "PAY", "to": "REFUSED", "trigger": "jobFailed", "order": 2, "errorCode": "NO_FUNDS" }
          ]
        }
        """;

    /// <summary>A question for the manager of the starter: a starter without a manager leaves the task with nobody.</summary>
    public const string Orphan = """
        {
          "schemaVersion": 1,
          "key": "buying.orphan",
          "owner": "buying",
          "name": { "en": "Question", "ar": "سؤال" },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "ASK", "kind": "task", "name": { "en": "Ask", "ar": "سؤال" },
              "task": { "title": { "en": "Answer the question", "ar": "أجب عن السؤال" }, "actors": { "managerOf": "starter" } } },
            { "code": "ANSWERED", "kind": "end", "name": { "en": "Answered", "ar": "تمت الإجابة" }, "outcome": "ANSWERED" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "ASK", "trigger": "automatic", "order": 1 },
            { "code": "DONE", "from": "ASK", "to": "ANSWERED", "trigger": "manual", "order": 1, "name": { "en": "Answer", "ar": "إجابة" } }
          ]
        }
        """;

    /// <summary>A vendor check: a buyer scores the vendor. Other definitions call it.</summary>
    public const string VendorCheck = """
        {
          "schemaVersion": 1,
          "key": "buying.vendor-check",
          "owner": "buying",
          "name": { "en": "Vendor check", "ar": "فحص المورد" },
          "variables": {
            "vendor": { "type": "string", "required": true },
            "score": { "type": "number" }
          },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "CHECK", "kind": "task", "name": { "en": "Check", "ar": "فحص" },
              "task": { "title": { "en": "Check {vars.vendor}", "ar": "فحص {vars.vendor}" }, "actors": { "groups": ["BUYERS"] } } },
            { "code": "CLEARED", "kind": "end", "name": { "en": "Cleared", "ar": "سليم" }, "outcome": "CLEARED" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "CHECK", "trigger": "automatic", "order": 1 },
            { "code": "SCORE", "from": "CHECK", "to": "CLEARED", "trigger": "manual", "order": 1, "name": { "en": "Score", "ar": "تقييم" },
              "form": [ { "key": "score", "label": { "en": "Score", "ar": "التقييم" }, "type": "number" } ] }
          ]
        }
        """;

    /// <summary>
    /// Dual control: two checks side by side, then a signature by someone who made neither check, then the filing,
    /// which goes back to the person who made the first check.
    /// </summary>
    public const string DualControl = """
        {
          "schemaVersion": 1,
          "key": "buying.dual",
          "owner": "buying",
          "name": { "en": "Dual control", "ar": "رقابة مزدوجة" },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "CHECKS", "kind": "fork", "name": { "en": "Checks", "ar": "الفحوص" },
              "branches": [ { "code": "A", "start": "A_CHECK" }, { "code": "B", "start": "B_CHECK" } ], "join": "all" },
            { "code": "A_CHECK", "kind": "task", "name": { "en": "First check", "ar": "الفحص الأول" },
              "task": { "title": { "en": "First check", "ar": "الفحص الأول" }, "actors": { "groups": ["CLERKS"] } } },
            { "code": "A_DONE", "kind": "end", "name": { "en": "First checked", "ar": "تم الفحص الأول" }, "outcome": "CHECKED" },
            { "code": "B_CHECK", "kind": "task", "name": { "en": "Second check", "ar": "الفحص الثاني" },
              "task": { "title": { "en": "Second check", "ar": "الفحص الثاني" }, "actors": { "groups": ["CLERKS"] } } },
            { "code": "B_DONE", "kind": "end", "name": { "en": "Second checked", "ar": "تم الفحص الثاني" }, "outcome": "CHECKED" },
            { "code": "APPROVE", "kind": "task", "name": { "en": "Sign", "ar": "توقيع" },
              "task": { "title": { "en": "Sign", "ar": "توقيع" }, "actors": { "groups": ["CLERKS"] } } },
            { "code": "FILE", "kind": "task", "name": { "en": "File", "ar": "حفظ" },
              "task": { "title": { "en": "File", "ar": "حفظ" }, "actors": { "groups": ["CLERKS"] }, "assignment": "retain", "retainFrom": "A_CHECK" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "APPROVED" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "CHECKS", "trigger": "automatic", "order": 1 },
            { "code": "JOINED", "from": "CHECKS", "to": "APPROVE", "trigger": "joined", "order": 1 },
            { "code": "A_OK", "from": "A_CHECK", "to": "A_DONE", "trigger": "manual", "order": 1, "name": { "en": "Checked", "ar": "تم الفحص" } },
            { "code": "B_OK", "from": "B_CHECK", "to": "B_DONE", "trigger": "manual", "order": 1, "name": { "en": "Checked", "ar": "تم الفحص" } },
            { "code": "SIGN", "from": "APPROVE", "to": "FILE", "trigger": "manual", "order": 1, "name": { "en": "Sign", "ar": "توقيع" },
              "rights": { "notActorOf": ["A_CHECK", "B_CHECK"] } },
            { "code": "FILED", "from": "FILE", "to": "DONE", "trigger": "manual", "order": 1, "name": { "en": "Filed", "ar": "تم الحفظ" } }
          ]
        }
        """;

    /// <summary>
    /// A gate: the case waits for the message `go`, and takes it only once it is ready or its opening time has come.
    /// </summary>
    public const string Gate = """
        {
          "schemaVersion": 1,
          "key": "buying.gate",
          "owner": "buying",
          "name": { "en": "Gate", "ar": "بوابة" },
          "variables": { "ready": { "type": "boolean" }, "openAt": { "type": "datetime" } },
          "messages": [ { "name": "go", "payload": { "level": { "type": "string" } }, "whenNotAwaited": "keep", "keepFor": "P7D" } ],
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "WAIT", "kind": "wait", "name": { "en": "Wait", "ar": "انتظار" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "WAIT", "trigger": "automatic", "order": 1 },
            { "code": "GO", "from": "WAIT", "to": "DONE", "trigger": "message", "order": 1, "message": "go",
              "condition": { "any": [ { "field": "vars.ready", "op": "eq", "value": true },
                                      { "field": "now", "op": "gte", "valueOf": "vars.openAt" } ] } }
          ]
        }
        """;

    /// <summary>A leave request: the requester names the employee, then the manager of that employee answers.</summary>
    public const string Leave = """
        {
          "schemaVersion": 1,
          "key": "buying.leave",
          "owner": "buying",
          "name": { "en": "Leave", "ar": "إجازة" },
          "variables": { "employee": { "type": "string" } },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "FILL", "kind": "task", "name": { "en": "Fill", "ar": "تعبئة" },
              "task": { "title": { "en": "Name the employee", "ar": "حدد الموظف" }, "actors": { "starter": true }, "fallback": { "groups": ["CLERKS"] } } },
            { "code": "ASK", "kind": "task", "name": { "en": "Ask", "ar": "سؤال" },
              "task": { "title": { "en": "Answer the request", "ar": "أجب عن الطلب" },
                "actors": { "managerOf": { "of": { "$": "vars.employee" } } }, "fallback": { "groups": ["CLERKS"] } } },
            { "code": "ANSWERED", "kind": "end", "name": { "en": "Answered", "ar": "تمت الإجابة" }, "outcome": "ANSWERED" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "FILL", "trigger": "automatic", "order": 1 },
            { "code": "SEND", "from": "FILL", "to": "ASK", "trigger": "manual", "order": 1, "name": { "en": "Send", "ar": "إرسال" },
              "form": [ { "key": "employee", "label": { "en": "Employee", "ar": "الموظف" }, "type": "text" } ] },
            { "code": "DONE", "from": "ASK", "to": "ANSWERED", "trigger": "manual", "order": 1, "name": { "en": "Answer", "ar": "إجابة" } }
          ]
        }
        """;

    /// <summary>Two signatures, one after the other: each step waits for a case action, and both actions have the same code.</summary>
    public const string Signing = """
        {
          "schemaVersion": 1,
          "key": "buying.signing",
          "owner": "buying",
          "name": { "en": "Signing", "ar": "توقيع" },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "FIRST", "kind": "wait", "name": { "en": "First signature", "ar": "التوقيع الأول" } },
            { "code": "SECOND", "kind": "wait", "name": { "en": "Second signature", "ar": "التوقيع الثاني" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Signed", "ar": "تم التوقيع" }, "outcome": "SIGNED" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "FIRST", "trigger": "automatic", "order": 1 },
            { "code": "APPROVE", "from": "FIRST", "to": "SECOND", "trigger": "manual", "order": 1, "on": "case",
              "name": { "en": "Approve", "ar": "اعتماد" }, "rights": { "allow": { "starter": true } } },
            { "code": "APPROVE", "from": "SECOND", "to": "DONE", "trigger": "manual", "order": 1, "on": "case",
              "name": { "en": "Approve", "ar": "اعتماد" }, "rights": { "allow": { "starter": true } } }
          ]
        }
        """;
}

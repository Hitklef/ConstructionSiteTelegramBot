using System.Globalization;

namespace IBK.Bots.Materials.Infrastructure.Reports;

/// <summary>
/// The four report functions of plan/15 §13 (the owner's layout «Макет_звіту_матеріали.xlsx», 2026-10-13), shipped by
/// this module's migration into schema <c>reports</c> (DB_SCHEMA §5): <c>SQL</c>, <c>STABLE</c>, <c>SECURITY
/// INVOKER</c>, executed by the read-only role. Each is one sheet of the materials workbook and one report of the
/// engine of part 19; the first is also the summary block, which the workbook computes from its rows.
/// <para>
/// What the layout calls a position is either a line of the current resource sheet, found by its number across
/// every version of the sheet, or something the foremen asked for that no sheet has — those are grouped by their
/// written name and numbered «Д-1», «Д-2»… per object in the order they were first asked for, exactly as the
/// layout's «Поза ПВР» tab does. The same grouping is written once (<see cref="OffSheetSql"/>) and read by every
/// function, so the three journals and the summary agree on which «Д-» is which.
/// </para>
/// <para>
/// The figures follow the layout's «Для розробника» tab: «замовлено» is what the office approved, a line closed by
/// hand counting what arrived (plan/15 §10); «отримано» is what the office posted; «заактовано» is the sum of the
/// current acts; the remainder on site is the difference; «очікується» is what was approved and has not arrived;
/// the money is the posted lines' sums as the documents wrote them. Units are the request's — a delivery line is
/// posted in the unit of the line it fills, and the office corrects a different packaging on the way (plan/16 §10).
/// </para>
/// </summary>
public static class MaterialsReportFunctions
{
    public const string Positions = "reports.materials_positions";

    public const string Requests = "reports.materials_requests";

    public const string Receipts = "reports.materials_receipts";

    public const string Acts = "reports.materials_acts";

    /// <summary>
    /// The off-sheet positions of an object, numbered: every distinct written name of a request line that resolved
    /// to no sheet position, in the order of the line that first named it, among the lines that still stand. A
    /// refused or withdrawn line that nobody else repeated is not a position of the site.
    /// </summary>
    private const string OffSheetSql = """
        off AS (
            SELECT i.object_id,
                   lower(btrim(i.name)) AS key,
                   min(i.name) AS name,
                   min(i.unit) AS unit,
                   min(i.id) AS first_id
            FROM materials.request_items i
            WHERE i.resource_item_id IS NULL
              AND i.rejected_at IS NULL
              AND i.cancelled_at IS NULL
              AND (p_object_ids IS NULL OR i.object_id = ANY (p_object_ids))
            GROUP BY i.object_id, lower(btrim(i.name))
        ),
        numbered AS (
            SELECT object_id, key, name, unit, first_id,
                   ('Д-' || (row_number() OVER (PARTITION BY object_id ORDER BY first_id))::text) AS pos_no
            FROM off
        )
        """;

    /// <summary>
    /// One row per position of the site — the sheet's, then the off-sheet ones — with everything the layout's
    /// «Звіт» tab computes for it. Since plan/15 §14 a position has a state: a material the estimator struck off
    /// stays a row of its own («вилучено»), with what was asked for under it while it was the sheet's, and whatever
    /// is written under its number afterwards is another row; a material that ran out is marked «закінчився».
    /// </summary>
    public static string PositionsSql { get; } = $"""
        CREATE OR REPLACE FUNCTION {Positions}(p_object_ids bigint[] DEFAULT NULL)
        RETURNS TABLE (
            object_name text,
            pos_no text,
            name text,
            unit text,
            off_sheet text,
            qty_plan numeric,
            qty_ordered numeric,
            qty_received numeric,
            qty_acted numeric,
            qty_on_site numeric,
            qty_expected numeric,
            qty_can_order numeric,
            bought_kop bigint,
            avg_price_kop bigint,
            left_value_kop bigint,
            price_plan_kop bigint,
            price_deviation numeric,
            signal text,
            state text)
        LANGUAGE sql
        STABLE
        SECURITY INVOKER
        AS $$
            WITH {OffSheetSql},
            live AS (
                SELECT p.object_id, p.pos_no, p.name, p.unit, p.qty_plan, p.price_plan_kop, p.id AS sort_id,
                       p.exhausted_at IS NOT NULL AS is_exhausted
                FROM materials.resource_items p
                JOIN materials.resource_versions v ON v.id = p.version_id AND v.is_current
                WHERE p.removed_at IS NULL
                  AND (p_object_ids IS NULL OR p.object_id = ANY (p_object_ids))
            ),
            struck AS (
                SELECT DISTINCT ON (p.object_id, p.pos_no)
                       p.object_id, p.pos_no, p.name, p.unit, p.qty_plan, p.price_plan_kop, p.id AS sort_id
                FROM materials.resource_items p
                WHERE p.removed_at IS NOT NULL
                  AND (p_object_ids IS NULL OR p.object_id = ANY (p_object_ids))
                ORDER BY p.object_id, p.pos_no, p.removed_at DESC, p.id DESC
            ),
            sheet AS (
                SELECT object_id, pos_no, name, unit, qty_plan, price_plan_kop, sort_id, false AS is_removed, is_exhausted
                FROM live
                UNION ALL
                SELECT object_id, pos_no, name, unit, qty_plan, price_plan_kop, sort_id, true, false
                FROM struck
            ),
            positions AS (
                SELECT object_id, pos_no, name, unit, qty_plan, price_plan_kop, false AS is_off, NULL::text AS key, 0 AS block, sort_id,
                       is_removed, is_exhausted
                FROM sheet
                UNION ALL
                SELECT object_id, pos_no, name, unit, NULL::numeric, NULL::bigint, true, key, 1, first_id, false, false
                FROM numbered
            ),
            lines AS (
                SELECT i.object_id,
                       ri.pos_no AS line_pos,
                       ri.removed_at IS NOT NULL AS line_removed,
                       CASE WHEN i.resource_item_id IS NULL THEN lower(btrim(i.name)) END AS line_key,
                       CASE WHEN i.approved_at IS NOT NULL AND i.rejected_at IS NULL AND i.cancelled_at IS NULL
                            THEN CASE WHEN i.closed_at IS NULL THEN i.qty_ordered ELSE d.delivered END
                            ELSE 0 END AS ordered,
                       d.delivered,
                       d.bought
                FROM materials.request_items i
                LEFT JOIN materials.resource_items ri ON ri.id = i.resource_item_id
                CROSS JOIN LATERAL (
                    SELECT coalesce(sum(x.qty), 0)::numeric AS delivered,
                           coalesce(sum(coalesce(x.sum_kop, round(x.qty * x.price_kop))), 0)::numeric AS bought
                    FROM materials.delivery_items x
                    WHERE x.request_item_id = i.id AND x.status = 'posted') d
                WHERE p_object_ids IS NULL OR i.object_id = ANY (p_object_ids)
            ),
            acts AS (
                SELECT a.object_id, ai.pos_no, lower(btrim(ai.name)) AS key, ai.qty,
                       EXISTS (SELECT 1 FROM sheet s WHERE s.object_id = a.object_id AND s.pos_no = ai.pos_no) AS on_sheet,
                       EXISTS (SELECT 1 FROM live s WHERE s.object_id = a.object_id AND s.pos_no = ai.pos_no) AS on_live
                FROM materials.act_items ai
                JOIN materials.acts a ON a.id = ai.act_id AND a.superseded_at IS NULL
                WHERE p_object_ids IS NULL OR a.object_id = ANY (p_object_ids)
            ),
            totals AS (
                SELECT p.*,
                       coalesce((SELECT sum(l.ordered) FROM lines l
                                 WHERE l.object_id = p.object_id
                                   AND ((NOT p.is_off AND l.line_pos = p.pos_no AND l.line_removed = p.is_removed) OR (p.is_off AND l.line_key = p.key))), 0)::numeric AS ordered,
                       coalesce((SELECT sum(l.delivered) FROM lines l
                                 WHERE l.object_id = p.object_id
                                   AND ((NOT p.is_off AND l.line_pos = p.pos_no AND l.line_removed = p.is_removed) OR (p.is_off AND l.line_key = p.key))), 0)::numeric AS received,
                       coalesce((SELECT sum(l.bought) FROM lines l
                                 WHERE l.object_id = p.object_id
                                   AND ((NOT p.is_off AND l.line_pos = p.pos_no AND l.line_removed = p.is_removed) OR (p.is_off AND l.line_key = p.key))), 0)::numeric AS bought,
                       coalesce((SELECT sum(a.qty) FROM acts a
                                 WHERE a.object_id = p.object_id
                                   AND ((NOT p.is_off AND a.pos_no = p.pos_no AND (a.on_live = NOT p.is_removed))
                                        OR (p.is_off AND NOT a.on_sheet AND a.key = p.key))), 0)::numeric AS acted
                FROM positions p
            )
            SELECT o.name::text,
                   t.pos_no::text,
                   t.name::text,
                   t.unit::text,
                   CASE WHEN t.is_off THEN 'Так' ELSE '' END,
                   t.qty_plan,
                   t.ordered,
                   t.received,
                   t.acted,
                   t.received - t.acted,
                   greatest(0, t.ordered - t.received),
                   CASE WHEN t.is_off OR t.is_removed THEN NULL ELSE t.qty_plan - t.ordered END,
                   round(t.bought)::bigint,
                   CASE WHEN t.received > 0 THEN round(t.bought / t.received)::bigint END,
                   CASE WHEN t.received > 0 AND t.received - t.acted > 0 THEN round((t.received - t.acted) * t.bought / t.received)::bigint ELSE 0 END,
                   t.price_plan_kop,
                   CASE WHEN t.received > 0 AND t.price_plan_kop > 0 THEN round((t.bought / t.received) / t.price_plan_kop - 1, 4) END,
                   CASE WHEN t.acted > t.received THEN 'Заактовано більше, ніж завезено'
                        WHEN NOT t.is_off AND NOT t.is_removed AND t.received > t.qty_plan THEN 'Перебір понад ПВР'
                        WHEN t.ordered - t.received > 0 THEN 'Очікується поставка'
                        WHEN t.is_off THEN 'Поза ПВР'
                        ELSE '' END,
                   CASE WHEN t.is_removed THEN 'вилучено'
                        WHEN t.is_exhausted THEN 'закінчився'
                        ELSE '' END
            FROM totals t
            JOIN core.objects o ON o.id = t.object_id
            ORDER BY o.name, t.block, t.sort_id;
        $$;
        """;

    /// <summary>The layout's «Заявки» tab: one row per request line, with the office's decision.</summary>
    public static string RequestsSql { get; } = $"""
        CREATE OR REPLACE FUNCTION {Requests}(p_object_ids bigint[] DEFAULT NULL)
        RETURNS TABLE (
            object_name text,
            request_date date,
            public_id text,
            foreman text,
            pos_no text,
            name text,
            unit text,
            qty numeric,
            decision text,
            expected_date date,
            over_plan text,
            decided_at timestamptz)
        LANGUAGE sql
        STABLE
        SECURITY INVOKER
        AS $$
            WITH {OffSheetSql}
            SELECT o.name::text,
                   (r.created_at AT TIME ZONE 'Europe/Kyiv')::date,
                   r.public_id::text,
                   u.full_name::text,
                   CASE WHEN i.resource_item_id IS NOT NULL THEN ri.pos_no ELSE coalesce(n.pos_no, '—') END::text,
                   i.name::text,
                   i.unit::text,
                   i.qty_ordered,
                   CASE WHEN i.rejected_at IS NOT NULL THEN 'Відхилено'
                        WHEN i.cancelled_at IS NOT NULL THEN 'Скасовано'
                        WHEN i.closed_at IS NOT NULL THEN 'Закрито'
                        WHEN i.approved_at IS NOT NULL THEN 'Погоджено'
                        ELSE 'Очікує' END,
                   i.expected_date,
                   CASE WHEN i.over_plan THEN 'Так' ELSE '' END,
                   coalesce(i.rejected_at, i.cancelled_at, i.closed_at, i.ordered_at, i.approved_at)
            FROM materials.request_items i
            JOIN materials.requests r ON r.id = i.request_id
            JOIN core.objects o ON o.id = r.object_id
            JOIN core.users u ON u.id = r.created_by
            LEFT JOIN materials.resource_items ri ON ri.id = i.resource_item_id
            LEFT JOIN numbered n ON i.resource_item_id IS NULL AND n.object_id = i.object_id AND n.key = lower(btrim(i.name))
            WHERE p_object_ids IS NULL OR i.object_id = ANY (p_object_ids)
            ORDER BY o.name, r.created_at, r.id, i.line_no;
        $$;
        """;

    /// <summary>
    /// The layout's «Отримання» tab: one row per line of every document that reached the office — read from a
    /// photograph, said in words or entered by hand — with the position it was counted against and whether it was
    /// posted. Documents the office refused, and ones nobody could read, are not receipts.
    /// </summary>
    public static string ReceiptsSql { get; } = $"""
        CREATE OR REPLACE FUNCTION {Receipts}(p_object_ids bigint[] DEFAULT NULL)
        RETURNS TABLE (
            object_name text,
            doc_date date,
            request_id text,
            delivery_id text,
            doc_no text,
            supplier text,
            name_in_doc text,
            unit text,
            qty numeric,
            price_kop bigint,
            sum_kop bigint,
            pos_no text,
            position_name text,
            line_status text,
            posted_at timestamptz,
            price_source text)
        LANGUAGE sql
        STABLE
        SECURITY INVOKER
        AS $$
            WITH {OffSheetSql}
            SELECT o.name::text,
                   coalesce(doc.doc_date, dl.doc_date, (dl.created_at AT TIME ZONE 'Europe/Kyiv')::date),
                   rq.public_id::text,
                   dl.public_id::text,
                   coalesce(doc.doc_no, dl.doc_no)::text,
                   coalesce(doc.supplier, dl.supplier)::text,
                   di.name_in_doc::text,
                   di.unit::text,
                   di.qty,
                   di.price_kop,
                   coalesce(di.sum_kop, round(di.qty * di.price_kop)::bigint),
                   CASE WHEN i.id IS NULL THEN ''
                        WHEN i.resource_item_id IS NOT NULL THEN ri.pos_no
                        ELSE coalesce(n.pos_no, '—') END::text,
                   coalesce(i.name, '')::text,
                   CASE di.status WHEN 'posted' THEN 'Проведено'
                                  WHEN 'reversed' THEN 'Сторновано'
                                  WHEN 'rejected' THEN 'Не враховано'
                                  WHEN 'question' THEN 'Питання'
                                  ELSE 'Очікує' END,
                   dl.posted_at,
                   CASE WHEN di.price_kop IS NULL THEN ''
                        WHEN di.price_source = 'plan' THEN 'планова'
                        WHEN di.price_source = 'foreman' THEN 'прораб'
                        WHEN di.price_source = 'office' THEN 'кошторисник'
                        ELSE 'з документа' END::text
            FROM materials.delivery_items di
            JOIN materials.deliveries dl ON dl.id = di.delivery_id
            JOIN core.objects o ON o.id = dl.object_id
            LEFT JOIN materials.delivery_documents doc ON doc.id = di.document_id
            LEFT JOIN materials.request_items i ON i.id = di.request_item_id
            LEFT JOIN materials.requests rq ON rq.id = i.request_id
            LEFT JOIN materials.resource_items ri ON ri.id = i.resource_item_id
            LEFT JOIN numbered n ON i.id IS NOT NULL AND i.resource_item_id IS NULL AND n.object_id = i.object_id AND n.key = lower(btrim(i.name))
            WHERE dl.status IN ('awaiting_office', 'posted', 'reversed')
              AND (p_object_ids IS NULL OR dl.object_id = ANY (p_object_ids))
            ORDER BY o.name, 2, dl.id, di.line_no;
        $$;
        """;

    /// <summary>
    /// The receipts function as the migration <c>Acts</c> installed it (2026-10-13) — without <c>price_source</c>,
    /// reading no column that <c>DeliveryForm</c> added; <c>DeliveryForm</c> replaces it with <see cref="ReceiptsSql"/>.
    /// </summary>
    public static string ReceiptsSqlAsOfActs { get; } = $"""
        CREATE OR REPLACE FUNCTION {Receipts}(p_object_ids bigint[] DEFAULT NULL)
        RETURNS TABLE (
            object_name text,
            doc_date date,
            request_id text,
            delivery_id text,
            doc_no text,
            supplier text,
            name_in_doc text,
            unit text,
            qty numeric,
            price_kop bigint,
            sum_kop bigint,
            pos_no text,
            position_name text,
            line_status text,
            posted_at timestamptz)
        LANGUAGE sql
        STABLE
        SECURITY INVOKER
        AS $$
            WITH {OffSheetSql}
            SELECT o.name::text,
                   coalesce(doc.doc_date, dl.doc_date, (dl.created_at AT TIME ZONE 'Europe/Kyiv')::date),
                   rq.public_id::text,
                   dl.public_id::text,
                   coalesce(doc.doc_no, dl.doc_no)::text,
                   coalesce(doc.supplier, dl.supplier)::text,
                   di.name_in_doc::text,
                   di.unit::text,
                   di.qty,
                   di.price_kop,
                   coalesce(di.sum_kop, round(di.qty * di.price_kop)::bigint),
                   CASE WHEN i.id IS NULL THEN ''
                        WHEN i.resource_item_id IS NOT NULL THEN ri.pos_no
                        ELSE coalesce(n.pos_no, '—') END::text,
                   coalesce(i.name, '')::text,
                   CASE di.status WHEN 'posted' THEN 'Проведено'
                                  WHEN 'rejected' THEN 'Не враховано'
                                  WHEN 'question' THEN 'Питання'
                                  ELSE 'Очікує' END,
                   dl.posted_at
            FROM materials.delivery_items di
            JOIN materials.deliveries dl ON dl.id = di.delivery_id
            JOIN core.objects o ON o.id = dl.object_id
            LEFT JOIN materials.delivery_documents doc ON doc.id = di.document_id
            LEFT JOIN materials.request_items i ON i.id = di.request_item_id
            LEFT JOIN materials.requests rq ON rq.id = i.request_id
            LEFT JOIN materials.resource_items ri ON ri.id = i.resource_item_id
            LEFT JOIN numbered n ON i.id IS NOT NULL AND i.resource_item_id IS NULL AND n.object_id = i.object_id AND n.key = lower(btrim(i.name))
            WHERE dl.status IN ('awaiting_office', 'posted')
              AND (p_object_ids IS NULL OR dl.object_id = ANY (p_object_ids))
            ORDER BY o.name, 2, dl.id, di.line_no;
        $$;
        """;


    /// <summary>The layout's «Акти» tab: the positions of every act that counts.</summary>
    public static string ActsSql { get; } = $"""
        CREATE OR REPLACE FUNCTION {Acts}(p_object_ids bigint[] DEFAULT NULL)
        RETURNS TABLE (
            object_name text,
            act_no text,
            act_date date,
            pos_no text,
            name text,
            unit text,
            qty numeric,
            uploaded_by text,
            uploaded_at timestamptz)
        LANGUAGE sql
        STABLE
        SECURITY INVOKER
        AS $$
            SELECT o.name::text,
                   a.act_no::text,
                   a.act_date,
                   ai.pos_no::text,
                   ai.name::text,
                   ai.unit::text,
                   ai.qty,
                   u.full_name::text,
                   a.uploaded_at
            FROM materials.act_items ai
            JOIN materials.acts a ON a.id = ai.act_id
            JOIN core.objects o ON o.id = a.object_id
            LEFT JOIN core.users u ON u.id = a.uploaded_by
            WHERE a.superseded_at IS NULL
              AND (p_object_ids IS NULL OR a.object_id = ANY (p_object_ids))
            ORDER BY o.name, a.act_date, a.id, ai.id;
        $$;
        """;

    /// <summary>The positions function's labels, on their own: the migration that replaces the function writes them again.</summary>
    public static string PositionsCommentSql { get; } = Comment($"{Positions}(bigint[])", """
        {"object_name":{"label":"Об'єкт"},"pos_no":{"label":"№ поз."},"name":{"label":"Найменування"},
         "unit":{"label":"Од."},"off_sheet":{"label":"Поза ПВР"},"qty_plan":{"label":"За ПВР","format":"number"},
         "qty_ordered":{"label":"Замовлено (погоджено)","format":"number"},"qty_received":{"label":"Отримано","format":"number"},
         "qty_acted":{"label":"Заактовано","format":"number"},"qty_on_site":{"label":"Залишок на об'єкті","format":"number"},
         "qty_expected":{"label":"Очікується","format":"number"},"qty_can_order":{"label":"Ще можна замовити за ПВР","format":"number"},
         "bought_kop":{"label":"Закуплено, грн","format":"money"},"avg_price_kop":{"label":"Сер. ціна закупівлі","format":"money"},
         "left_value_kop":{"label":"Сума незаактованого залишку, грн","format":"money"},"price_plan_kop":{"label":"Кошторисна ціна","format":"money"},
         "price_deviation":{"label":"Відхил. ціни","format":"percent"},"signal":{"label":"Сигнал"},"state":{"label":"Стан"}}
        """);

    /// <summary>The labels and formats the renderers read off each function's comment (DB_SCHEMA §5).</summary>
    public static string CommentsSql { get; } = string.Join(
        "\n",
        PositionsCommentSql,
        Comment($"{Requests}(bigint[])", """
            {"object_name":{"label":"Об'єкт"},"request_date":{"label":"Дата","format":"date"},"public_id":{"label":"№ заявки"},
             "foreman":{"label":"Прораб"},"pos_no":{"label":"Поз."},"name":{"label":"Найменування"},"unit":{"label":"Од."},
             "qty":{"label":"К-сть","format":"number"},"decision":{"label":"Рішення кошторисника"},
             "expected_date":{"label":"Очікується","format":"date"},"over_plan":{"label":"Понад ПВР?"},
             "decided_at":{"label":"Коли вирішено","format":"datetime"}}
            """),
        Comment($"{Receipts}(bigint[])", """
            {"object_name":{"label":"Об'єкт"},"doc_date":{"label":"Дата","format":"date"},"request_id":{"label":"№ заявки"},
             "delivery_id":{"label":"№ поставки"},"doc_no":{"label":"№ видаткової"},"supplier":{"label":"Постачальник"},
             "name_in_doc":{"label":"Найменування у видатковій"},"unit":{"label":"Од."},"qty":{"label":"К-сть","format":"number"},
             "price_kop":{"label":"Ціна за од.","format":"money"},"sum_kop":{"label":"Сума","format":"money"},
             "pos_no":{"label":"Поз. ПВР / Д-"},"position_name":{"label":"Позиція заявки"},"line_status":{"label":"Стан"},
             "posted_at":{"label":"Проведено","format":"datetime"},"price_source":{"label":"Джерело ціни"}}
            """),
        Comment($"{Acts}(bigint[])", """
            {"object_name":{"label":"Об'єкт"},"act_no":{"label":"№ акту"},"act_date":{"label":"Дата акту","format":"date"},
             "pos_no":{"label":"Поз."},"name":{"label":"Найменування"},"unit":{"label":"Од."},
             "qty":{"label":"Заактовано за цим актом","format":"number"},"uploaded_by":{"label":"Завантажив"},
             "uploaded_at":{"label":"Коли","format":"datetime"}}
            """));

    /// <summary>
    /// The positions function as the migration <c>Acts</c> of 2026-10-13 installed it — without the <c>state</c>
    /// column, reading no column that <c>SheetPositionStates</c> added. A migration is a snapshot of one moment:
    /// <c>Acts</c> installs this body, <c>SheetPositionStates</c> replaces it with <see cref="PositionsSql"/> and
    /// restores it on the way down. The three other functions have not changed since <c>Acts</c>, so it installs
    /// them live.
    /// </summary>
    public static string PositionsSqlAsOfActs { get; } = $"""
        CREATE OR REPLACE FUNCTION {Positions}(p_object_ids bigint[] DEFAULT NULL)
        RETURNS TABLE (
            object_name text,
            pos_no text,
            name text,
            unit text,
            off_sheet text,
            qty_plan numeric,
            qty_ordered numeric,
            qty_received numeric,
            qty_acted numeric,
            qty_on_site numeric,
            qty_expected numeric,
            qty_can_order numeric,
            bought_kop bigint,
            avg_price_kop bigint,
            left_value_kop bigint,
            price_plan_kop bigint,
            price_deviation numeric,
            signal text)
        LANGUAGE sql
        STABLE
        SECURITY INVOKER
        AS $$
            WITH {OffSheetSql},
            sheet AS (
                SELECT p.object_id, p.pos_no, p.name, p.unit, p.qty_plan, p.price_plan_kop, p.id AS sort_id
                FROM materials.resource_items p
                JOIN materials.resource_versions v ON v.id = p.version_id AND v.is_current
                WHERE p_object_ids IS NULL OR p.object_id = ANY (p_object_ids)
            ),
            positions AS (
                SELECT object_id, pos_no, name, unit, qty_plan, price_plan_kop, false AS is_off, NULL::text AS key, 0 AS block, sort_id
                FROM sheet
                UNION ALL
                SELECT object_id, pos_no, name, unit, NULL::numeric, NULL::bigint, true, key, 1, first_id
                FROM numbered
            ),
            lines AS (
                SELECT i.object_id,
                       ri.pos_no AS line_pos,
                       CASE WHEN i.resource_item_id IS NULL THEN lower(btrim(i.name)) END AS line_key,
                       CASE WHEN i.approved_at IS NOT NULL AND i.rejected_at IS NULL AND i.cancelled_at IS NULL
                            THEN CASE WHEN i.closed_at IS NULL THEN i.qty_ordered ELSE d.delivered END
                            ELSE 0 END AS ordered,
                       d.delivered,
                       d.bought
                FROM materials.request_items i
                LEFT JOIN materials.resource_items ri ON ri.id = i.resource_item_id
                CROSS JOIN LATERAL (
                    SELECT coalesce(sum(x.qty), 0)::numeric AS delivered,
                           coalesce(sum(coalesce(x.sum_kop, round(x.qty * x.price_kop))), 0)::numeric AS bought
                    FROM materials.delivery_items x
                    WHERE x.request_item_id = i.id AND x.status = 'posted') d
                WHERE p_object_ids IS NULL OR i.object_id = ANY (p_object_ids)
            ),
            acts AS (
                SELECT a.object_id, ai.pos_no, lower(btrim(ai.name)) AS key, ai.qty,
                       EXISTS (SELECT 1 FROM sheet s WHERE s.object_id = a.object_id AND s.pos_no = ai.pos_no) AS on_sheet
                FROM materials.act_items ai
                JOIN materials.acts a ON a.id = ai.act_id AND a.superseded_at IS NULL
                WHERE p_object_ids IS NULL OR a.object_id = ANY (p_object_ids)
            ),
            totals AS (
                SELECT p.*,
                       coalesce((SELECT sum(l.ordered) FROM lines l
                                 WHERE l.object_id = p.object_id
                                   AND ((NOT p.is_off AND l.line_pos = p.pos_no) OR (p.is_off AND l.line_key = p.key))), 0)::numeric AS ordered,
                       coalesce((SELECT sum(l.delivered) FROM lines l
                                 WHERE l.object_id = p.object_id
                                   AND ((NOT p.is_off AND l.line_pos = p.pos_no) OR (p.is_off AND l.line_key = p.key))), 0)::numeric AS received,
                       coalesce((SELECT sum(l.bought) FROM lines l
                                 WHERE l.object_id = p.object_id
                                   AND ((NOT p.is_off AND l.line_pos = p.pos_no) OR (p.is_off AND l.line_key = p.key))), 0)::numeric AS bought,
                       coalesce((SELECT sum(a.qty) FROM acts a
                                 WHERE a.object_id = p.object_id
                                   AND ((NOT p.is_off AND a.pos_no = p.pos_no) OR (p.is_off AND NOT a.on_sheet AND a.key = p.key))), 0)::numeric AS acted
                FROM positions p
            )
            SELECT o.name::text,
                   t.pos_no::text,
                   t.name::text,
                   t.unit::text,
                   CASE WHEN t.is_off THEN 'Так' ELSE '' END,
                   t.qty_plan,
                   t.ordered,
                   t.received,
                   t.acted,
                   t.received - t.acted,
                   greatest(0, t.ordered - t.received),
                   CASE WHEN t.is_off THEN NULL ELSE t.qty_plan - t.ordered END,
                   round(t.bought)::bigint,
                   CASE WHEN t.received > 0 THEN round(t.bought / t.received)::bigint END,
                   CASE WHEN t.received > 0 AND t.received - t.acted > 0 THEN round((t.received - t.acted) * t.bought / t.received)::bigint ELSE 0 END,
                   t.price_plan_kop,
                   CASE WHEN t.received > 0 AND t.price_plan_kop > 0 THEN round((t.bought / t.received) / t.price_plan_kop - 1, 4) END,
                   CASE WHEN t.acted > t.received THEN 'Заактовано більше, ніж завезено'
                        WHEN NOT t.is_off AND t.received > t.qty_plan THEN 'Перебір понад ПВР'
                        WHEN t.ordered - t.received > 0 THEN 'Очікується поставка'
                        WHEN t.is_off THEN 'Поза ПВР'
                        ELSE '' END
            FROM totals t
            JOIN core.objects o ON o.id = t.object_id
            ORDER BY o.name, t.block, t.sort_id;
        $$;
        """;

    /// <summary>Every statement <c>Acts</c> runs, in order — the functions of 2026-10-13 (the receipts body before <c>DeliveryForm</c>).</summary>
    public static IReadOnlyList<string> AllAsOfActs { get; } = [PositionsSqlAsOfActs, RequestsSql, ReceiptsSqlAsOfActs, ActsSql, CommentsSql];

    /// <summary>Every statement that puts the functions as they are now into a database, in order.</summary>
    public static IReadOnlyList<string> All { get; } = [PositionsSql, RequestsSql, ReceiptsSql, ActsSql, CommentsSql];

    /// <summary>What <c>Down</c> removes.</summary>
    public static IReadOnlyList<string> Dropped { get; } =
    [
        $"DROP FUNCTION IF EXISTS {Positions}(bigint[]);",
        $"DROP FUNCTION IF EXISTS {Requests}(bigint[]);",
        $"DROP FUNCTION IF EXISTS {Receipts}(bigint[]);",
        $"DROP FUNCTION IF EXISTS {Acts}(bigint[]);",
    ];

    private static string Comment(string signature, string labels) =>
        string.Create(CultureInfo.InvariantCulture, $"COMMENT ON FUNCTION {signature} IS '{Compact(labels)}';");

    /// <summary>The JSON as one line, with the quotes a SQL literal needs doubled.</summary>
    private static string Compact(string labels) =>
        string.Join(' ', labels.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Replace("'", "''", StringComparison.Ordinal);
}

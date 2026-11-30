using System.Windows;

namespace NetEngineerPro.UI.Localization;

/// <summary>English/Arabic UI strings. Arabic switches the whole window to right-to-left layout.</summary>
public static class Loc
{
    public static string Language { get; private set; } = "en";
    public static bool IsRtl => Language == "ar";
    public static FlowDirection Flow => IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    public static event Action? Changed;

    public static void Set(string lang)
    {
        Language = lang == "ar" ? "ar" : "en";
        foreach (Window w in Application.Current.Windows) w.FlowDirection = Flow;
        Changed?.Invoke();
    }

    public static string T(string key) => (IsRtl ? Ar : En).TryGetValue(key, out var v) ? v : En.TryGetValue(key, out var e) ? e : key;

    static readonly Dictionary<string, string> En = new()
    {
        ["app"] = "NetEngineer Pro",
        ["nav.dashboard"] = "Dashboard", ["nav.discovery"] = "Network Discovery", ["nav.devices"] = "Devices", ["nav.ports"] = "Switch Port Monitor",
        ["nav.faults"] = "Fault Diagnostics", ["nav.available"] = "Available Ports", ["nav.topology"] = "Network Topology", ["nav.path"] = "Network Path Finder",
        ["nav.locator"] = "MAC/IP Locator", ["nav.vlan"] = "VLAN Management", ["nav.stp"] = "Spanning Tree", ["nav.lag"] = "Link Aggregation", ["nav.ipam"] = "IPAM",
        ["nav.performance"] = "Performance Monitoring", ["nav.traffic"] = "Traffic Analysis", ["nav.poe"] = "PoE Management", ["nav.fiber"] = "Fiber Diagnostics",
        ["nav.backups"] = "Configuration Backups", ["nav.templates"] = "Configuration Templates", ["nav.ssh"] = "SSH Terminal", ["nav.toolbox"] = "Network Toolbox",
        ["nav.inventory"] = "Asset Inventory", ["nav.rack"] = "Rack Management", ["nav.security"] = "Security and Compliance", ["nav.firmware"] = "Firmware Management",
        ["nav.alarms"] = "Alarms and Events", ["nav.timeline"] = "Network Timeline", ["nav.incidents"] = "Incident Management", ["nav.reports"] = "Reports",
        ["nav.ai"] = "NetEngineer AI", ["nav.settings"] = "Settings",
        ["search"] = "Search switch, IP, MAC, port, VLAN, site, alarm…", ["project"] = "Project", ["readonly"] = "Read-only mode", ["changemode"] = "Change mode",
        ["simulated"] = "SIMULATED DATA — demonstration network", ["refresh"] = "Refresh", ["export"] = "Export", ["diagnose"] = "Diagnose Port", ["locate"] = "Locate Device",
        ["scan"] = "Run Network Health Scan", ["save"] = "Save", ["cancel"] = "Cancel", ["close"] = "Close", ["add"] = "Add", ["delete"] = "Delete", ["edit"] = "Edit",
        ["pollnow"] = "Poll now", ["start"] = "Start", ["stop"] = "Stop", ["test"] = "Test", ["apply"] = "Apply", ["yes"] = "Yes", ["no"] = "No",
        ["status"] = "Status", ["hostname"] = "Hostname", ["ip"] = "IP address", ["vendor"] = "Manufacturer", ["model"] = "Model", ["serial"] = "Serial number",
        ["firmware"] = "Firmware", ["site"] = "Site", ["building"] = "Building", ["floor"] = "Floor", ["cabinet"] = "Cabinet", ["ports.total"] = "Total ports",
        ["ports.connected"] = "Connected", ["ports.disconnected"] = "Disconnected", ["ports.available"] = "Available", ["ports.disabled"] = "Disabled", ["ports.faulty"] = "Faulty",
        ["cpu"] = "CPU", ["memory"] = "Memory", ["temperature"] = "Temperature", ["uptime"] = "Uptime", ["lastpoll"] = "Last poll", ["role"] = "Role",
        ["legend.connected"] = "Connected", ["legend.disconnected"] = "Disconnected", ["legend.fault"] = "Confirmed fault", ["legend.suspected"] = "Suspected fault",
        ["legend.errors"] = "Errors / unstable", ["legend.disabled"] = "Disabled", ["legend.uplink"] = "Uplink/trunk", ["legend.poe"] = "PoE active", ["legend.lock"] = "Security",
        ["planned"] = "Planned", ["planned.text"] = "This module is part of a later development phase and is not implemented in this release. Nothing on this page is simulated or presented as working.",
        ["partial"] = "Partially implemented",
        ["kpi.switches"] = "Total switches", ["kpi.online"] = "Online", ["kpi.offline"] = "Offline", ["kpi.unreachable"] = "Unreachable / not monitorable",
        ["kpi.ports"] = "Physical ports", ["kpi.cablefaults"] = "Confirmed cable faults", ["kpi.suspected"] = "Suspected port faults", ["kpi.errors"] = "High error ports",
        ["kpi.flapping"] = "Flapping ports", ["kpi.critical"] = "Critical alarms", ["kpi.warning"] = "Warning alarms", ["kpi.highbw"] = "High-bandwidth interfaces",
        ["kpi.poe"] = "PoE consumption", ["kpi.availability"] = "Availability (24 h)", ["kpi.health"] = "Network health score", ["freshness"] = "Data freshness",
        ["language"] = "Language", ["theme"] = "Theme", ["light"] = "Light", ["dark"] = "Dark",
        ["confirm.title"] = "Confirmation required", ["setup.title"] = "First-time setup",
    };

    static readonly Dictionary<string, string> Ar = new()
    {
        ["app"] = "NetEngineer Pro",
        ["nav.dashboard"] = "لوحة المعلومات", ["nav.discovery"] = "اكتشاف الشبكة", ["nav.devices"] = "الأجهزة", ["nav.ports"] = "مراقبة منافذ السويتش",
        ["nav.faults"] = "تشخيص الأعطال", ["nav.available"] = "المنافذ المتاحة", ["nav.topology"] = "مخطط الشبكة", ["nav.path"] = "مسار الشبكة",
        ["nav.locator"] = "تحديد موقع MAC/IP", ["nav.vlan"] = "إدارة VLAN", ["nav.stp"] = "Spanning Tree", ["nav.lag"] = "تجميع الروابط", ["nav.ipam"] = "إدارة عناوين IP",
        ["nav.performance"] = "مراقبة الأداء", ["nav.traffic"] = "تحليل الحركة", ["nav.poe"] = "إدارة PoE", ["nav.fiber"] = "تشخيص الألياف",
        ["nav.backups"] = "نسخ الإعدادات", ["nav.templates"] = "قوالب الإعدادات", ["nav.ssh"] = "طرفية SSH", ["nav.toolbox"] = "أدوات الشبكة",
        ["nav.inventory"] = "جرد الأصول", ["nav.rack"] = "إدارة الخزائن", ["nav.security"] = "الأمن والامتثال", ["nav.firmware"] = "إدارة البرامج الثابتة",
        ["nav.alarms"] = "الإنذارات والأحداث", ["nav.timeline"] = "الخط الزمني للشبكة", ["nav.incidents"] = "إدارة الحوادث", ["nav.reports"] = "التقارير",
        ["nav.ai"] = "مساعد NetEngineer الذكي", ["nav.settings"] = "الإعدادات",
        ["search"] = "ابحث عن سويتش أو IP أو MAC أو منفذ أو VLAN أو موقع…", ["project"] = "المشروع", ["readonly"] = "وضع القراءة فقط", ["changemode"] = "وضع التعديل",
        ["simulated"] = "بيانات محاكاة — شبكة تجريبية", ["refresh"] = "تحديث", ["export"] = "تصدير", ["diagnose"] = "تشخيص المنفذ", ["locate"] = "تحديد موقع الجهاز",
        ["scan"] = "فحص صحة الشبكة", ["save"] = "حفظ", ["cancel"] = "إلغاء", ["close"] = "إغلاق", ["add"] = "إضافة", ["delete"] = "حذف", ["edit"] = "تعديل",
        ["pollnow"] = "استطلاع الآن", ["start"] = "بدء", ["stop"] = "إيقاف", ["test"] = "اختبار", ["apply"] = "تطبيق", ["yes"] = "نعم", ["no"] = "لا",
        ["status"] = "الحالة", ["hostname"] = "اسم الجهاز", ["ip"] = "عنوان IP", ["vendor"] = "الشركة المصنعة", ["model"] = "الموديل", ["serial"] = "الرقم التسلسلي",
        ["firmware"] = "البرنامج الثابت", ["site"] = "الموقع", ["building"] = "المبنى", ["floor"] = "الطابق", ["cabinet"] = "الخزانة", ["ports.total"] = "إجمالي المنافذ",
        ["ports.connected"] = "متصلة", ["ports.disconnected"] = "غير متصلة", ["ports.available"] = "متاحة", ["ports.disabled"] = "معطلة", ["ports.faulty"] = "معطوبة",
        ["cpu"] = "المعالج", ["memory"] = "الذاكرة", ["temperature"] = "الحرارة", ["uptime"] = "مدة التشغيل", ["lastpoll"] = "آخر استطلاع", ["role"] = "الدور",
        ["legend.connected"] = "متصل", ["legend.disconnected"] = "غير متصل", ["legend.fault"] = "عطل مؤكد", ["legend.suspected"] = "عطل مشتبه",
        ["legend.errors"] = "أخطاء / غير مستقر", ["legend.disabled"] = "معطل", ["legend.uplink"] = "وصلة صاعدة", ["legend.poe"] = "PoE فعال", ["legend.lock"] = "قيود أمنية",
        ["planned"] = "مخطط", ["planned.text"] = "هذه الوحدة جزء من مرحلة تطوير لاحقة وغير منفذة في هذا الإصدار. لا شيء في هذه الصفحة محاكى أو معروض على أنه يعمل.",
        ["partial"] = "منفذ جزئياً",
        ["kpi.switches"] = "إجمالي السويتشات", ["kpi.online"] = "متصلة", ["kpi.offline"] = "غير متصلة", ["kpi.unreachable"] = "لا يمكن مراقبتها",
        ["kpi.ports"] = "المنافذ الفيزيائية", ["kpi.cablefaults"] = "أعطال كابلات مؤكدة", ["kpi.suspected"] = "أعطال منافذ مشتبهة", ["kpi.errors"] = "منافذ بأخطاء عالية",
        ["kpi.flapping"] = "منافذ متذبذبة", ["kpi.critical"] = "إنذارات حرجة", ["kpi.warning"] = "إنذارات تحذيرية", ["kpi.highbw"] = "واجهات عالية الاستخدام",
        ["kpi.poe"] = "استهلاك PoE", ["kpi.availability"] = "التوفر (24 ساعة)", ["kpi.health"] = "مؤشر صحة الشبكة", ["freshness"] = "حداثة البيانات",
        ["language"] = "اللغة", ["theme"] = "المظهر", ["light"] = "فاتح", ["dark"] = "داكن",
        ["confirm.title"] = "مطلوب تأكيد", ["setup.title"] = "الإعداد الأولي",
    };
}

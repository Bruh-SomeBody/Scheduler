using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Data;

/// <summary>Демонстрационная школа: 18 классов, типовой план, учителя с ограничениями.</summary>
public static class DemoData
{
    private static string[] Names => L.Language switch { "uk" => NamesUk, "en" => NamesEn, _ => NamesRu };

    private static readonly string[] NamesUk =
    [
        "Іваненко Марія Петрівна", "Шевченко Олексій Вікторович", "Коваленко Ольга Миколаївна", "Бондаренко Дмитро Сергійович",
        "Ткаченко Олена Андріївна", "Кравченко Ганна Михайлівна", "Олійник Ігор Володимирович", "Шевчук Тетяна Іванівна",
        "Поліщук Наталія Юріївна", "Мельник Сергій Олександрович", "Бойко Ірина Геннадіївна", "Ковальчук Світлана Павлівна",
        "Лисенко Андрій Олегович", "Савченко Юлія Валеріївна", "Руденко Людмила Борисівна", "Марченко Костянтин Євгенович",
        "Петренко Марина Анатоліївна", "Мороз Галина Федорівна", "Кравчук Віра Степанівна", "Клименко Оксана Дмитрівна",
        "Павленко Павло Миколайович", "Левченко Надія Вікторівна", "Карпенко Оксана Ігорівна", "Захарченко Роман Ілліч",
        "Харченко Дарина Олексіївна", "Гончаренко Катерина Романівна", "Литвиненко Лариса Василівна", "Яковенко Віктор Петрович",
        "Гриценко Алла Леонідівна", "Романенко Зоя Костянтинівна", "Власенко Ніна Германівна", "Сидоренко Поліна Олегівна",
        "Кириленко Валентина Іванівна", "Тарасенко Євген Максимович", "Білик Римма Аркадіївна", "Кушнір Інна Сергіївна",
        "Мазур Жанна Юріївна", "Антоненко Тамара Миколаївна", "Тимошенко Гліб Андрійович", "Дорошенко Лілія Русланівна",
    ];

    private static readonly string[] NamesEn =
    [
        "Mary Johnson", "Alex Smith", "Olivia Brown", "Daniel Wilson", "Emily Taylor", "Anna Davies", "Ian Evans", "Tanya Thomas",
        "Natalie Roberts", "Sam Walker", "Irene Wright", "Susan Hughes", "Andrew Green", "Julia Hall", "Lucy Wood", "Kevin Clarke",
        "Marina Lewis", "Grace Harris", "Vera Jackson", "Kate Turner", "Paul Martin", "Nadia White", "Oksana Cooper", "Robert Hill",
        "Diana Moore", "Kathryn Ward", "Laura King", "Victor Baker", "Alice Scott", "Zoe Adams", "Nina Mitchell", "Pauline Carter",
        "Valerie Phillips", "Eugene Parker", "Rita Collins", "Inna Stewart", "Jane Morris", "Tamara Rogers", "Glen Cook", "Lily Bell",
    ];

    private static readonly string[] NamesRu =
    [
        "Иванова Мария Петровна", "Смирнов Алексей Викторович", "Кузнецова Ольга Николаевна", "Попов Дмитрий Сергеевич",
        "Васильева Елена Андреевна", "Соколова Анна Михайловна", "Михайлов Игорь Владимирович", "Новикова Татьяна Ивановна",
        "Фёдорова Наталья Юрьевна", "Морозов Сергей Александрович", "Волкова Ирина Геннадьевна", "Алексеева Светлана Павловна",
        "Лебедев Андрей Олегович", "Семёнова Юлия Валерьевна", "Егорова Людмила Борисовна", "Павлов Константин Евгеньевич",
        "Козлова Марина Анатольевна", "Степанова Галина Фёдоровна", "Николаева Вера Степановна", "Орлова Ксения Дмитриевна",
        "Андреев Павел Николаевич", "Макарова Надежда Викторовна", "Никитина Оксана Игоревна", "Захаров Роман Ильич",
        "Зайцева Дарья Алексеевна", "Соловьёва Екатерина Романовна", "Борисова Лариса Васильевна", "Яковлев Виктор Петрович",
        "Григорьева Алла Леонидовна", "Романова Зоя Константиновна", "Воробьёва Нина Германовна", "Сергеева Полина Олеговна",
        "Кириллова Валентина Ивановна", "Тарасов Евгений Максимович", "Белова Римма Аркадьевна", "Комарова Инна Сергеевна",
        "Медведева Жанна Юрьевна", "Антонова Тамара Николаевна", "Тимофеев Глеб Андреевич", "Ершова Лилия Рашидовна",
    ];

    public static Project Create()
    {
        var p = new Project();
        p.Settings.EnsureBells();
        Norms.AddStandardSubjects(p);

        var gym = new Room { Name = L.T("Спортзал"), Capacity = 2, Notes = L.T("Два класса одновременно") };
        p.Rooms.Add(gym);
        var pe = p.Subjects.First(s => s.Name == L.T("Фізична культура"));
        var home = new Dictionary<Guid, Guid>(); // учитель → его аудитория

        (int grade, string letters)[] layout =
        [
            (1, L.T("АБ")), (2, L.T("АБ")), (3, L.T("А")), (4, L.T("А")), (5, L.T("АБ")), (6, L.T("АБ")),
            (7, L.T("АБ")), (8, L.T("АБ")), (9, L.T("АБ")), (10, L.T("А")), (11, L.T("А")),
        ];
        foreach (var (grade, letters) in layout)
            foreach (var l in letters)
                p.Classes.Add(new SchoolClass
                {
                    Grade = grade,
                    Letter = l.ToString(),
                    MaxLessonsPerDay = Norms.MaxLessonsPerDay(grade),
                });

        var nameIdx = 0;
        var roomNo = 101;

        // Начальная школа: у каждого класса свой учитель и кабинет
        foreach (var c in p.Classes.Where(c => c.Grade <= 4))
        {
            var full = Names[nameIdx++];
            var room = new Room { Name = L.F("Ауд. {0}", roomNo++) };
            p.Rooms.Add(room);
            var t = new Teacher { FullName = full, ShortName = Teacher.MakeShort(full) };
            p.Teachers.Add(t);
            c.ClassTeacherId = t.Id;
            home[t.Id] = room.Id;
        }

        foreach (var c in p.SortedClasses()) Norms.FillStandardCurriculum(p, c);

        // Деление на группы: иностранный язык с 5 класса, информатика с 7
        foreach (var it in p.Curriculum)
        {
            var s = p.FindSubject(it.SubjectId)!;
            var c = p.FindClass(it.ClassId)!;
            var std = Norms.Standard.FirstOrDefault(x => L.T(x.Name) == s.Name);
            if (std is { Split: true } && c.Grade >= 5) it.IsSplit = true;
        }

        TeacherAssigner.Assign(p, createMissing: true, maxLoad: 25, namePool: Names.Skip(nameIdx).ToList());

        // Кабинеты для учителей-предметников
        roomNo = 201;
        foreach (var t in p.Teachers.Where(t => !home.ContainsKey(t.Id)))
        {
            var teachesPe = p.Curriculum.Any(i => i.SubjectId == pe.Id && (i.TeacherId == t.Id || i.Group2TeacherId == t.Id));
            if (teachesPe) continue;
            var r = new Room { Name = L.F("Ауд. {0}", roomNo++) };
            p.Rooms.Add(r);
            home[t.Id] = r.Id;
        }
        foreach (var x in RoomPlan.Slots(p))
        {
            var slot = x;
            if (x.SubjectId == pe.Id) slot.Room = gym.Id;
            else if (x.TeacherId is { } tid && home.TryGetValue(tid, out var own)) slot.Room = own;
        }

        // Классные руководители для 5–11 классов
        var specialists = p.Teachers.Where(t => !p.Classes.Any(c => c.Grade <= 4 && c.ClassTeacherId == t.Id)).ToList();
        var k = 0;
        foreach (var c in p.SortedClasses().Where(c => c.Grade >= 5 && c.ClassTeacherId is null))
            c.ClassTeacherId = specialists[k++ % specialists.Count].Id;

        // Ограничения учителей — как в реальной жизни
        var math = p.Subjects.First(s => s.Name == L.T("Алгебра"));
        var mathTeacher = p.Teachers.Where(t => p.Curriculum.Any(i => i.SubjectId == math.Id && i.TeacherId == t.Id))
            .OrderBy(t => p.TeacherHours(t.Id)).FirstOrDefault();
        if (mathTeacher != null)
        {
            for (var per = 0; per < Week.MaxPeriods; per++) mathTeacher.Availability[0][per] = (int)SlotState.Unavailable;
            mathTeacher.Notes = L.T("Не работает по понедельникам");
        }

        var phys = p.Subjects.First(s => s.Name == L.T("Фізика"));
        var physTeacher = p.Teachers.FirstOrDefault(t => p.Curriculum.Any(i => i.SubjectId == phys.Id && i.TeacherId == t.Id));
        if (physTeacher != null)
        {
            for (var per = 0; per < Week.MaxPeriods; per++) physTeacher.Availability[2][per] = (int)SlotState.Unavailable;
            physTeacher.Notes = L.T("Методический день — среда");
        }

        var lang = p.Subjects.First(s => s.Name == L.T("Англійська мова"));
        var langTeacher = p.Teachers.LastOrDefault(t => p.Curriculum.Any(i => i.SubjectId == lang.Id && (i.TeacherId == t.Id || i.Group2TeacherId == t.Id)));
        if (langTeacher != null)
        {
            for (var d = 0; d < Week.MaxDays; d++) langTeacher.Availability[d][0] = (int)SlotState.Undesired;
            langTeacher.Notes = L.T("По возможности не ставить первым уроком");
        }

        var peTeacher = p.Teachers.LastOrDefault(t => p.Curriculum.Any(i => i.SubjectId == pe.Id && i.TeacherId == t.Id));
        if (peTeacher != null)
        {
            for (var per = 4; per < Week.MaxPeriods; per++) peTeacher.Availability[4][per] = (int)SlotState.Unavailable;
            peTeacher.Notes = L.T("В пятницу только до 4-го урока");
        }

        foreach (var it in p.Curriculum)
        {
            if (p.FindTeacher(it.TeacherId) is { } t1) t1.SetTeaches(it.SubjectId, true);
            if (it.IsSplit && p.FindTeacher(it.Group2TeacherId) is { } t2) t2.SetTeaches(it.Group2SubjectId ?? it.SubjectId, true);
        }
        p.Normalize();
        return p;
    }
}

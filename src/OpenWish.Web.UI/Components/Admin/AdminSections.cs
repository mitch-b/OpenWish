namespace OpenWish.Web.UI.Components.Admin;

/// <summary>One page of the administration console. Add new administrator settings by adding a section here.</summary>
/// <param name="Id">The <c>?section=</c> value in the console URL.</param>
/// <param name="LabelKey">The localized menu label.</param>
/// <param name="Icon">An icon from the OpenWish sprite.</param>
/// <param name="Component">The component that renders the section. It must inject what it needs and enforce nothing itself:
/// the page requires the administrator policy, and each service method checks the caller again.</param>
public sealed record AdminSection(string Id, string LabelKey, string Icon, Type Component);

public static class AdminSections
{
    public static IReadOnlyList<AdminSection> All { get; } =
    [
        new("overview", "Admin.SectionOverview", "info-circle", typeof(AdminOverviewSection)),
        new("people", "Admin.SectionPeople", "people", typeof(AdminPeopleSection)),
        new("registration", "Admin.SectionRegistration", "person-plus", typeof(AdminRegistrationSection)),
        new("email", "Admin.SectionEmail", "envelope", typeof(AdminEmailSection)),
    ];

    public static AdminSection Find(string? id) => All.FirstOrDefault(section => section.Id == id) ?? All[0];
}
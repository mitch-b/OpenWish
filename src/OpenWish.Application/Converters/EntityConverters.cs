using System.Diagnostics.CodeAnalysis;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;

namespace OpenWish.Application.Converters;

internal static class EntityConverters
{
    [return: NotNullIfNotNull(nameof(user))]
    public static ApplicationUserModel? ToModel(this ApplicationUser? user) => user is null ? null : new()
    {
        Id = user.Id,
        UserName = user.UserName!,
        Email = user.Email!
    };

    public static TModel WithEntityFields<TModel>(this TModel model, BaseEntity entity)
        where TModel : BaseEntityModel
    {
        model.Id = entity.Id;
        model.PublicId = entity.PublicId;
        model.Deleted = entity.Deleted;
        model.RowVersion = entity.RowVersion?.ToArray() ?? [];
        model.CreatedOn = entity.CreatedOn;
        model.UpdatedOn = entity.UpdatedOn;
        return model;
    }
}
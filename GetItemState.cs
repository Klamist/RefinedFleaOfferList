using System.Linq;
using EFT.InventoryLogic;

namespace RefinedFleaListPlugin
{
    public static class GetItemState
    {
        public static (float current, float max) Get(Item item)
        {
            var repairables = item.GetItemComponentsInChildren<RepairableComponent>(true).ToList();
            if (repairables.Any())
            {
                float current = repairables.Sum(component => component.Durability);
                float max = repairables.Sum(component => component.MaxDurability);
                return (current, max);
            }

            if (item.TryGetItemComponent<ArmorHolderComponent>(out var armorHolder) && armorHolder.MoveAbleArmorSlots.Any())
            {
                float current = armorHolder.MoveAbleArmorPlates.Count();
                float max = armorHolder.MoveAbleArmorSlots.Count();
                return (current, max);
            }

            if (item.TryGetItemComponent<MedKitComponent>(out var medKit))
                return (medKit.HpResource, medKit.MaxHpResource);

            if (item.TryGetItemComponent<FoodDrinkComponent>(out var foodDrink))
                return (foodDrink.HpPercent, foodDrink.MaxResource);

            if (item.TryGetItemComponent<ResourceComponent>(out var resource))
                return (resource.Value, resource.MaxResource);

            if (item.TryGetItemComponent<SideEffectComponent>(out var sideEffect))
                return (sideEffect.Value, sideEffect.MaxResource);

            if (item.TryGetItemComponent<KeyComponent>(out var key))
            {
                int remaining = key.Template.MaximumNumberOfUsage - key.NumberOfUsages;
                return (remaining, key.Template.MaximumNumberOfUsage);
            }

            if (item is RepairKit kit)
                return (kit.Resource, kit.MaxRepairResource);

            return (0, 0);
        }
    }
}

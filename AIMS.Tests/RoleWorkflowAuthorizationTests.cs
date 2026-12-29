using System.Reflection;
using AIMS.Web.Ui.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace AIMS.Tests;

public sealed class RoleWorkflowAuthorizationTests
{
    private static AuthorizeAttribute ControllerAuthorization(Type controller) =>
        controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true).Single();

    private static AuthorizeAttribute ActionAuthorization(Type controller, string action, Type? parameterType = null)
    {
        var method = controller.GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Where(x => x.Name == action)
            .Where(x => parameterType == null || x.GetParameters().Any(p => p.ParameterType == parameterType))
            .Single();
        return method.GetCustomAttributes<AuthorizeAttribute>(inherit: true).Single();
    }

    [Fact]
    public void SmartReorder_IsOwnerOnly_UntilSuggestionsAreWarehouseScoped()
    {
        Assert.Equal("Owner", ControllerAuthorization(typeof(SmartReorderController)).Roles);
    }

    [Fact]
    public void CustomerPortal_IsCustomerOnly()
    {
        Assert.Equal("Customer", ControllerAuthorization(typeof(CustomerPortalController)).Roles);
    }

    [Fact]
    public void SalesController_AllowsOnlyEmployeeSalesRoles()
    {
        Assert.Equal("Owner,Manager,Sales Staff", ControllerAuthorization(typeof(SalesController)).Roles);
    }

    [Fact]
    public void StockController_ExcludesSalesStaffAndCustomers()
    {
        Assert.Equal("Owner,Manager,Storekeeper", ControllerAuthorization(typeof(StockController)).Roles);
    }

    [Fact]
    public void PurchaseApproval_IsOwnerOrManagerOnly()
    {
        Assert.Equal("Owner,Manager", ActionAuthorization(
            typeof(InventoryWorkflowController), nameof(InventoryWorkflowController.ApprovePurchaseOrder)).Roles);
    }

    [Fact]
    public void GoodsReceiving_IsLimitedToInventoryRoles()
    {
        Assert.Equal("Owner,Manager,Storekeeper", ActionAuthorization(
            typeof(InventoryWorkflowController), nameof(InventoryWorkflowController.CreateReceipt)).Roles);
        Assert.Equal("Owner,Manager,Storekeeper", ActionAuthorization(
            typeof(InventoryWorkflowController), nameof(InventoryWorkflowController.PostReceipt)).Roles);
    }

    [Fact]
    public void SalesFulfilment_AllowsSalesRolesButReturnPostingRequiresApproval()
    {
        Assert.Equal("Owner,Manager,Sales Staff", ActionAuthorization(
            typeof(InventoryWorkflowController), nameof(InventoryWorkflowController.FulfillSale)).Roles);
        Assert.Equal("Owner,Manager", ActionAuthorization(
            typeof(InventoryWorkflowController), nameof(InventoryWorkflowController.PostReturn)).Roles);
    }

    [Fact]
    public void StockAdjustmentApproval_IsOwnerOrManagerOnly()
    {
        Assert.Equal("Owner,Manager", ActionAuthorization(
            typeof(InventoryWorkflowController), nameof(InventoryWorkflowController.ApproveAdjustment)).Roles);
        Assert.Equal("Owner,Manager", ActionAuthorization(
            typeof(InventoryWorkflowController), nameof(InventoryWorkflowController.RejectAdjustment)).Roles);
    }

    [Fact]
    public void CustomerAndStaffRequestControllers_UseSrsRoleBoundaries()
    {
        Assert.Equal("Customer", ControllerAuthorization(typeof(CustomerPortalController)).Roles);

        // SRS v1.5 FR-PORT-05 permits Sales Staff to convert customer order requests.
        Assert.Equal("Owner,Manager,Sales Staff", ControllerAuthorization(typeof(CustomerOrderRequestsController)).Roles);

        // Customer return approval/rejection remains an Owner/Manager operation.
        Assert.Equal("Owner,Manager", ControllerAuthorization(typeof(CustomerReturnRequestsController)).Roles);
    }

    [Fact]
    public void WriteActions_RequireAntiforgery_ForWorkflowControllers()
    {
        var controllers = new[]
        {
            typeof(InventoryWorkflowController),
            typeof(StockController),
            typeof(SmartReorderController),
            typeof(CustomerPortalController)
        };

        foreach (var controller in controllers)
        {
            var postActions = controller.GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .Where(method => method.GetCustomAttribute<HttpPostAttribute>() != null);

            foreach (var action in postActions)
            {
                Assert.True(
                    action.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>() != null,
                    $"{controller.Name}.{action.Name} must validate anti-forgery tokens.");
            }
        }
    }
}
